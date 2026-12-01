// SPDX-License-Identifier: GPL-3.0-only

#include "llvm/ADT/ArrayRef.h"
#include "llvm/Support/SHA256.h"
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <new>

#if defined(_WIN32)
#define MSYNC_SHA_API __declspec(dllexport)
#else
#define MSYNC_SHA_API __attribute__((visibility("default")))
#endif

namespace {
struct SHA256Context {
  llvm::SHA256 Digest;
  std::size_t Bytes = 0;
};

// LLVM 22 shifts its 32-bit byte count before widening the final bit length.
constexpr std::size_t MaximumBytes = (std::size_t{1} << 29) - 1;
}

extern "C" MSYNC_SHA_API void *LLVMMsyncSHA256V1Create() noexcept {
  return new (std::nothrow) SHA256Context;
}

extern "C" MSYNC_SHA_API int
LLVMMsyncSHA256V1Update(void *Handle, const std::uint8_t *Data,
                        std::size_t Length) noexcept {
  auto &State = *static_cast<SHA256Context *>(Handle);
  if (Length > MaximumBytes - State.Bytes)
    return 1;
  State.Digest.update(llvm::ArrayRef<std::uint8_t>(Data, Length));
  State.Bytes += Length;
  return 0;
}

extern "C" MSYNC_SHA_API void
LLVMMsyncSHA256V1Finish(void *Handle, std::uint8_t *Output) noexcept {
  auto Result = static_cast<SHA256Context *>(Handle)->Digest.final();
  std::memcpy(Output, Result.data(), Result.size());
}

extern "C" MSYNC_SHA_API void LLVMMsyncSHA256V1Dispose(void *Handle) noexcept {
  delete static_cast<SHA256Context *>(Handle);
}
