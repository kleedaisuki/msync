// SPDX-License-Identifier: GPL-3.0-only

#include "llvm-c/LLJIT.h"
#include "llvm/ADT/ScopeExit.h"
#include "llvm/ExecutionEngine/Orc/CompileUtils.h"
#include "llvm/ExecutionEngine/Orc/IRPartitionLayer.h"
#include "llvm/ExecutionEngine/Orc/LLJIT.h"
#include "llvm/ExecutionEngine/Orc/RTDyldObjectLinkingLayer.h"
#include "llvm/ExecutionEngine/Orc/SelfExecutorProcessControl.h"
#include "llvm/ExecutionEngine/SectionMemoryManager.h"
#include "llvm/Support/ThreadPool.h"
#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstddef>
#include <cstdint>
#include <map>
#include <mutex>
#include <string>
#include <vector>

#if defined(_WIN32)
#define MSYNC_ORC_API __declspec(dllexport)
#else
#define MSYNC_ORC_API __attribute__((visibility("default")))
#endif

// Borrowed strings remain valid for the duration of a telemetry callback.
struct MsyncOrcEventV1 {
  std::uint64_t started_ns, duration_ns, instructions, queue_ns, object_bytes;
  std::uint32_t kind, partition, functions, workers, status;
  const char *first_symbol, *last_symbol, *reason;
};
static_assert(sizeof(MsyncOrcEventV1) == 88);
using MsyncOrcObserverV1 = void (*)(void *, const MsyncOrcEventV1 *);

namespace {
using namespace llvm;
using namespace llvm::orc;

constexpr unsigned MaximumWorkers = 3;
constexpr unsigned MinimumInstructions = 4096;
constexpr char Recipe[] = "eager-coarse-v1;module-order;ir>=4096;functions>=2*workers;workers<=3";

enum Phase : unsigned { Decision = 1, Extract, Codegen, Executor, Ready };
enum Outcome : unsigned { Success = 0, Failure, Cancelled };

struct Clock {
  std::uint64_t unix_ns;
  std::chrono::steady_clock::time_point steady;
  static Clock start() {
    return {static_cast<std::uint64_t>(std::chrono::duration_cast<std::chrono::nanoseconds>(
                std::chrono::system_clock::now().time_since_epoch()).count()),
            std::chrono::steady_clock::now()};
  }
  std::uint64_t elapsed() const {
    return static_cast<std::uint64_t>(std::chrono::duration_cast<std::chrono::nanoseconds>(
        std::chrono::steady_clock::now() - steady).count());
  }
};

struct Work {
  unsigned functions = 0;
  std::uint64_t instructions = 0;
  std::string first, last;
};

void include(Work &work, const Function &function) {
  if (function.isDeclaration() || !function.getName().starts_with("hpir_function_")) return;
  ++work.functions;
  work.instructions += function.getInstructionCount();
  StringRef name = function.getName();
  if (work.first.empty()) work.first.assign(name.data(), name.size());
  work.last.assign(name.data(), name.size());
}

Work describe(const Module &module) {
  Work work;
  for (const auto &function : module) include(work, function);
  return work;
}

struct Record {
  MsyncOrcEventV1 event{};
  std::string first, last, reason;
};

class Trace {
  struct Selection { Clock clock; Work work; unsigned partition; };
  std::atomic<bool> recording{false};
  std::mutex mutex;
  std::vector<Record> records;
  std::map<std::string, Selection> selected;
  std::map<std::string, unsigned> partitions;
  unsigned nextPartition = 0;
  unsigned workers = 1;

public:
  bool enabled() const { return recording.load(std::memory_order_relaxed); }
  void reset(bool enabled, unsigned count) {
    std::lock_guard lock(mutex);
    records.clear(); selected.clear(); partitions.clear(); nextPartition = 0;
    workers = count;
    recording.store(enabled, std::memory_order_relaxed);
  }
  void record(Phase phase, const Work &work, unsigned partition, const char *reason,
              Outcome outcome, const Clock *clock = nullptr,
              std::uint64_t queue = 0, std::uint64_t bytes = 0) {
    if (!enabled() && outcome == Success) return;
    std::optional<Clock> instant;
    if (!clock) { instant = Clock::start(); clock = &*instant; }
    Record record;
    record.event = {clock ? clock->unix_ns : 0, clock ? clock->elapsed() : 0,
                    work.instructions, queue, bytes, phase, partition,
                    work.functions, workers, outcome, nullptr, nullptr, nullptr};
    record.first = work.first; record.last = work.last; record.reason = reason;
    std::lock_guard lock(mutex);
    records.push_back(std::move(record));
  }
  void beginExtraction(const Work &work, Clock clock) {
    std::lock_guard lock(mutex);
    unsigned id = ++nextPartition;
    partitions[work.first] = id;
    selected.emplace(work.first, Selection{clock, work, id});
  }
  void endExtraction(const Work &work) {
    std::optional<Selection> selection;
    {
      std::lock_guard lock(mutex);
      auto found = selected.find(work.first);
      if (found == selected.end()) return;
      selection = std::move(found->second);
      selected.erase(found);
    }
    record(Extract, selection->work, selection->partition, "independent-context", Success, &selection->clock);
  }
  unsigned partition(const Work &work) {
    std::lock_guard lock(mutex);
    auto found = partitions.find(work.first);
    return found == partitions.end() ? 0 : found->second;
  }
  void replay(MsyncOrcObserverV1 observer, void *context) {
    std::vector<Record> ready;
    {
      std::lock_guard lock(mutex);
      ready.swap(records);
      selected.clear(); partitions.clear();
      recording.store(false, std::memory_order_relaxed);
    }
    if (!observer) return;
    for (auto &record : ready) {
      record.event.first_symbol = record.first.c_str();
      record.event.last_symbol = record.last.c_str();
      record.event.reason = record.reason.c_str();
      observer(context, &record.event);
    }
  }
};

Error contextual(Error error, StringRef operation, const Work &work) {
  std::string message = (operation + " for '" + work.first + "' through '" + work.last + "'").str();
  return joinErrors(make_error<StringError>(message, inconvertibleErrorCode()), std::move(error));
}

class PooledCompiler final : public IRCompileLayer::IRCompiler {
  struct Slot { std::unique_ptr<TMOwningSimpleCompiler> compiler; bool busy = false; };
  JITTargetMachineBuilder target;
  std::array<Slot, MaximumWorkers> slots;
  std::mutex mutex;
  std::condition_variable available;
  std::shared_ptr<Trace> trace;

  Expected<std::size_t> acquire(const Work &work, std::uint64_t &queue) {
    std::optional<Clock> waiting;
    if (trace->enabled()) waiting = Clock::start();
    std::unique_lock lock(mutex);
    available.wait(lock, [&] {
      return std::any_of(slots.begin(), slots.end(), [](const Slot &slot) { return !slot.busy; });
    });
    queue = waiting ? waiting->elapsed() : 0;
    auto slot = std::find_if(slots.begin(), slots.end(), [](const Slot &slot) { return !slot.busy; });
    if (!slot->compiler) {
      std::optional<Clock> clock;
      if (trace->enabled()) clock = Clock::start();
      auto machine = target.createTargetMachine();
      if (!machine) return machine.takeError();
      slot->compiler = std::make_unique<TMOwningSimpleCompiler>(std::move(*machine));
      trace->record(Codegen, work, trace->enabled() ? trace->partition(work) : 0,
                    "target-machine-create", Success, clock ? &*clock : nullptr);
    }
    slot->busy = true;
    return static_cast<std::size_t>(slot - slots.begin());
  }
  void release(std::size_t index) {
    {
      std::lock_guard lock(mutex);
      slots[index].busy = false;
    }
    available.notify_one();
  }

public:
  PooledCompiler(JITTargetMachineBuilder target, std::unique_ptr<TMOwningSimpleCompiler> first,
                 std::shared_ptr<Trace> trace)
      : IRCompiler(first->getManglingOptions()), target(std::move(target)), trace(std::move(trace)) {
    slots[0].compiler = std::move(first);
  }
  Expected<std::unique_ptr<MemoryBuffer>> operator()(Module &module) override {
    std::optional<Clock> waiting;
    Work work;
    if (trace->enabled()) { waiting = Clock::start(); work = describe(module); }
    std::uint64_t queue = 0;
    auto acquired = acquire(work, queue);
    if (!acquired) {
      if (work.first.empty()) work = describe(module);
      trace->record(Codegen, work, trace->partition(work), "target-machine-create", Failure,
                    waiting ? &*waiting : nullptr);
      return contextual(acquired.takeError(), "create partition target machine", work);
    }
    auto leased = scope_exit([&] { release(*acquired); });
    std::optional<Clock> clock;
    if (trace->enabled()) clock = Clock::start();
    auto object = (*slots[*acquired].compiler)(module);
    if (!object) {
      if (work.first.empty()) work = describe(module);
      trace->record(Codegen, work, trace->partition(work), "machine-code", Failure,
                    clock ? &*clock : nullptr, queue);
      return contextual(object.takeError(), "generate native partition", work);
    }
    trace->record(Codegen, work, trace->enabled() ? trace->partition(work) : 0,
                  "machine-code", Success, clock ? &*clock : nullptr, queue, (*object)->getBufferSize());
    return std::move(*object);
  }
};

ThreadPoolStrategy compilerThreads() {
  auto strategy = hardware_concurrency(MaximumWorkers);
  strategy.Limit = true;
  return strategy;
}

class Dispatcher final : public TaskDispatcher {
  StdThreadPool pool;
  ThreadPoolTaskGroup group;
  std::atomic<bool> parallel{false};
  std::shared_ptr<Trace> trace;

  void run(std::unique_ptr<Task> task, std::optional<Clock> clock, bool asynchronous) {
    std::uint64_t queue = clock ? clock->elapsed() : 0;
    task->run();
    task.reset();
    trace->record(Executor, {}, 0, asynchronous ? "parallel-task" : "inline-task", Success,
                  clock ? &*clock : nullptr, queue);
  }

public:
  explicit Dispatcher(std::shared_ptr<Trace> trace)
      : pool(compilerThreads()), group(pool), trace(std::move(trace)) {}
  unsigned workers() const { return pool.getMaxConcurrency(); }
  void setParallel(bool enabled) { parallel.store(enabled, std::memory_order_relaxed); }
  void dispatch(std::unique_ptr<Task> task) override {
    std::optional<Clock> clock;
    if (trace->enabled()) clock = Clock::start();
    if (!parallel.load(std::memory_order_relaxed)) return run(std::move(task), clock, false);
    pool.async(group, [this, task = std::move(task), clock]() mutable { run(std::move(task), clock, true); });
  }
  void drain() { pool.wait(group); }
  void shutdown() override { drain(); }
};

class ExtractLayer final : public IRLayer {
  IRLayer &base;
  std::shared_ptr<Trace> trace;

public:
  ExtractLayer(ExecutionSession &session, IRLayer &base, std::shared_ptr<Trace> trace)
      : IRLayer(session, base.getManglingOptions()), base(base), trace(std::move(trace)) {}
  void emit(std::unique_ptr<MaterializationResponsibility> responsibility, ThreadSafeModule module) override {
    if (trace->enabled()) module.withModuleDo([&](Module &m) { trace->endExtraction(describe(m)); });
    base.emit(std::move(responsibility), std::move(module));
  }
};

class CoarseJit final : public LLJIT {
  std::shared_ptr<Trace> trace;
  Dispatcher &dispatcher;
  std::unique_ptr<ExtractLayer> extracted;
  std::unique_ptr<IRPartitionLayer> partitioned;
  SymbolLookupSet pending;
  ResourceTrackerSP pendingTracker;
  Work pendingWork;
  bool pendingCoarse = false;
  std::uint64_t limit = 0;

  std::optional<IRPartitionLayer::GlobalValueSet> select(IRPartitionLayer::GlobalValueSet requested) {
    if (!limit || requested.empty()) return std::nullopt;
    std::optional<Clock> clock;
    if (trace->enabled()) clock = Clock::start();
    IRPartitionLayer::GlobalValueSet selected;
    Work work;
    for (const auto &global : (*requested.begin())->getParent()->global_values()) {
      if (requested.find(&global) == requested.end()) continue;
      selected.insert(&global);
      if (const auto *function = dyn_cast<Function>(&global)) include(work, *function);
      if (work.instructions >= limit) break;
    }
    if (clock) trace->beginExtraction(work, *clock);
    return selected;
  }
  void clearPending() {
    pending = SymbolLookupSet(); pendingTracker.reset(); pendingWork = {}; pendingCoarse = false;
    dispatcher.setParallel(false);
  }
  void discardAbandoned() {
    if (!pendingTracker || !pendingTracker->isDefunct()) return;
    trace->record(Ready, pendingWork, 0, "tracker-removed-before-lookup", Cancelled);
    clearPending();
  }

public:
  CoarseJit(LLJITBuilderState &state, Error &error, Dispatcher &dispatcher, std::shared_ptr<Trace> trace)
      : LLJIT(state, error), trace(std::move(trace)), dispatcher(dispatcher) {
    if (error) return;
    extracted = std::make_unique<ExtractLayer>(*ES, *InitHelperTransformLayer, this->trace);
    partitioned = std::make_unique<IRPartitionLayer>(*ES, *extracted);
    partitioned->setPartitionFunction([this](auto requested) { return select(std::move(requested)); });
  }
  ~CoarseJit() override { dispatcher.drain(); }

  Error add(ResourceTrackerSP tracker, ThreadSafeModule module, bool recording) {
    discardAbandoned();
    trace->reset(recording, dispatcher.workers());
    std::optional<Clock> clock;
    if (recording) clock = Clock::start();
    Work work;
    module.withModuleDo([&](Module &m) { work = describe(m); });
    unsigned workers = dispatcher.workers();
    bool coarse = workers > 1 && work.functions >= workers * 2 && work.instructions >= MinimumInstructions;
    const char *reason = coarse ? "coarse-module" : workers <= 1 ? "single-worker" :
                         work.functions < workers * 2 ? "function-count" : "ir-work";
    trace->record(Decision, work, 0, reason, Success, clock ? &*clock : nullptr);
    limit = coarse ? (work.instructions + workers - 1) / workers : 0;
    dispatcher.setParallel(coarse);
    SymbolLookupSet symbols;
    if (coarse) module.withModuleDo([&](Module &m) {
      for (const auto &function : m)
        if (!function.isDeclaration() && function.getName().starts_with("hpir_function_"))
          symbols.add(mangleAndIntern(function.getName()));
    });
    Error added = Error::success();
    if (!coarse) added = addIRModule(tracker, std::move(module));
    else if (auto error = module.withModuleDo([&](Module &m) { return applyDataLayout(m); })) added = std::move(error);
    else added = partitioned->add(tracker, std::move(module));
    if (added) {
      dispatcher.drain(); dispatcher.setParallel(false);
      trace->record(Ready, work, 0, "add-module", Failure);
      return contextual(std::move(added), "add native module", work);
    }
    pending = std::move(symbols); pendingTracker = std::move(tracker);
    pendingWork = std::move(work); pendingCoarse = coarse;
    return Error::success();
  }

  Expected<ExecutorAddr> lookupReady(StringRef name) {
    discardAbandoned();
    if (!pendingTracker) return lookup(name);
    std::optional<Clock> clock;
    if (trace->enabled()) clock = Clock::start();
    if (pendingCoarse) {
      auto result = ES->lookup({{Main, JITDylibLookupFlags::MatchAllSymbols}}, std::move(pending));
      dispatcher.drain(); dispatcher.setParallel(false);
      if (!result) {
        trace->record(Ready, pendingWork, 0, "batch-symbols", Failure, clock ? &*clock : nullptr);
        Error error = contextual(result.takeError(), "materialize native module", pendingWork);
        clearPending();
        return std::move(error);
      }
    }
    auto result = lookup(name);
    trace->record(Ready, pendingWork, 0, pendingCoarse ? "all-symbols-ready" : "ordinary-module",
                  result ? Success : Failure, clock ? &*clock : nullptr);
    clearPending();
    return result;
  }
  void telemetry(MsyncOrcObserverV1 observer, void *context) {
    discardAbandoned();
    trace->replay(observer, context);
  }
};

LLVMErrorRef create(LLVMOrcLLJITRef *result, LLVMOrcLLJITBuilderRef builder) {
  *result = nullptr;
  std::unique_ptr<LLJITBuilder> state(builder ? reinterpret_cast<LLJITBuilder *>(builder) : new LLJITBuilder());
  if (state->ES || state->EPC || state->NumCompileThreads || state->CreateCompileFunction)
    return wrap(make_error<StringError>("The msync ORC bridge requires ownership of the executor and compile dispatcher",
                                         inconvertibleErrorCode()));
  auto trace = std::make_shared<Trace>();
  auto dispatcher = std::make_unique<Dispatcher>(trace);
  auto *drain = dispatcher.get();
  auto control = SelfExecutorProcessControl::Create(nullptr, std::move(dispatcher));
  if (!control) return wrap(control.takeError());
  state->setExecutorProcessControl(std::move(*control));
  state->setSupportConcurrentCompilation(false);
  state->setCompileFunctionCreator([trace](JITTargetMachineBuilder target)
      -> Expected<std::unique_ptr<IRCompileLayer::IRCompiler>> {
    auto machine = target.createTargetMachine();
    if (!machine) return machine.takeError();
    auto first = std::make_unique<TMOwningSimpleCompiler>(std::move(*machine));
    return std::make_unique<PooledCompiler>(std::move(target), std::move(first), trace);
  });
  if (auto error = state->prepareForConstruction()) return wrap(std::move(error));
  if (!state->CreateObjectLinkingLayer && state->JTMB->getTargetTriple().isOSBinFormatCOFF()) {
    state->setObjectLinkingLayerCreator(
        [](ExecutionSession &session) -> Expected<std::unique_ptr<ObjectLayer>> {
          // COFF ADDR32NB requires one ordered code/RO/RW allocation per object.
          auto layer = std::make_unique<RTDyldObjectLinkingLayer>(
              session, [](const MemoryBuffer &) { return std::make_unique<SectionMemoryManager>(nullptr, true); });
          layer->setOverrideObjectFlagsWithResponsibilityFlags(true);
          layer->setAutoClaimResponsibilityForObjectSymbols(true);
          return std::unique_ptr<ObjectLayer>(std::move(layer));
        });
  }
  Error error = Error::success();
  auto jit = std::make_unique<CoarseJit>(*state, error, *drain, trace);
  if (error) return wrap(std::move(error));
  if (state->NotifyCreated)
    if (auto error = state->NotifyCreated(*jit)) return wrap(std::move(error));
  *result = reinterpret_cast<LLVMOrcLLJITRef>(static_cast<LLJIT *>(jit.release()));
  return LLVMErrorSuccess;
}
} // namespace

extern "C" MSYNC_ORC_API std::uint32_t LLVMMsyncOrcV1ABI() noexcept { return 1; }
extern "C" MSYNC_ORC_API const char *LLVMMsyncOrcV1Recipe() noexcept { return Recipe; }
extern "C" MSYNC_ORC_API LLVMErrorRef
LLVMMsyncOrcV1Create(LLVMOrcLLJITRef *result, LLVMOrcLLJITBuilderRef builder) noexcept {
  return create(result, builder);
}
extern "C" MSYNC_ORC_API LLVMErrorRef
LLVMMsyncOrcV1AddIRModule(LLVMOrcLLJITRef jit, LLVMOrcResourceTrackerRef tracker,
                         LLVMOrcThreadSafeModuleRef module, int recording) noexcept {
  std::unique_ptr<ThreadSafeModule> owned(reinterpret_cast<ThreadSafeModule *>(module));
  return wrap(reinterpret_cast<CoarseJit *>(jit)->add(
      ResourceTrackerSP(reinterpret_cast<ResourceTracker *>(tracker)), std::move(*owned), recording != 0));
}
extern "C" MSYNC_ORC_API LLVMErrorRef
LLVMMsyncOrcV1Lookup(LLVMOrcLLJITRef jit, LLVMOrcJITTargetAddress *address, const char *name) noexcept {
  auto result = reinterpret_cast<CoarseJit *>(jit)->lookupReady(name);
  if (!result) { *address = 0; return wrap(result.takeError()); }
  *address = result->getValue();
  return LLVMErrorSuccess;
}
extern "C" MSYNC_ORC_API void
LLVMMsyncOrcV1Telemetry(LLVMOrcLLJITRef jit, MsyncOrcObserverV1 observer, void *context) noexcept {
  reinterpret_cast<CoarseJit *>(jit)->telemetry(observer, context);
}
