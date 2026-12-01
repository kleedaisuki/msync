#define _DEFAULT_SOURCE
#define _POSIX_C_SOURCE 200809L
#include <errno.h>
#include <stdint.h>
#include <string.h>
#include <sys/mman.h>
#include <time.h>
#include <unistd.h>

#if defined(__x86_64__)
#include <immintrin.h>
#endif

enum { DehydratedData = 207 };

struct startup_layout {
    uint64_t magic;
    uint64_t image_bytes;
    uint64_t bitmap_words;
    uint64_t pointer_sites;
    uint64_t stream_commands;
};

struct startup_receipt {
    uint64_t image_bytes;
    uint64_t bitmap_words;
    uint64_t pointer_sites;
    uint64_t stream_commands;
    uint64_t copy_ns;
    uint64_t rebase_ns;
    uint64_t materialize_ns;
    uint64_t relocation_lanes;
};

struct startup_release {
    uint64_t page_bytes;
    uint64_t duration_ns;
    int32_t error;
};

extern const struct startup_layout msync_startup_header;
extern const uint64_t msync_startup_bitmap[];
extern const unsigned char msync_startup_image[];
extern void *__real_RhpGetModuleSection(void *handle, int id, int *length);

static struct startup_receipt receipt;

static uint64_t monotonic_ns(void)
{
    struct timespec time;
    if (clock_gettime(CLOCK_MONOTONIC, &time) != 0)
        return 0;
    return (uint64_t)time.tv_sec * UINT64_C(1000000000) + (uint64_t)time.tv_nsec;
}

static uint64_t elapsed(uint64_t begin, uint64_t end)
{
    return begin && end >= begin ? end - begin : 0;
}

static void rebase(uint64_t *image, const uint64_t *bitmap, uint64_t words)
{
    for (uint64_t index = 0; index < words; ++index) {
        uint64_t bits = bitmap[index];
        uint64_t *chunk = image + index * 64;

        while (bits) {
            uint64_t *slot = chunk + __builtin_ctzll(bits);
            *slot += (uintptr_t)slot;
            bits &= bits - 1;
        }
    }
}

#if defined(__x86_64__)
__attribute__((target("avx2")))
static void copy_rebased(uint64_t *image, uint64_t bytes)
{
    const unsigned char *source = msync_startup_image;
    const uint64_t full = bytes / 512;
    const __m256i bit = _mm256_setr_epi64x(1, 2, 4, 8);
    const __m256i zero = _mm256_setzero_si256();
    const __m256i stride = _mm256_set1_epi64x(32);
    __m256i address = _mm256_add_epi64(_mm256_set1_epi64x((uintptr_t)image),
                                       _mm256_setr_epi64x(0, 8, 16, 24));

    for (uint64_t i = 0; i < full; ++i) {
        uint64_t bits = msync_startup_bitmap[i];
        for (unsigned j = 0; j < 16; ++j) {
            const __m256i group = _mm256_set1_epi64x(bits);
            const __m256i none = _mm256_cmpeq_epi64(_mm256_and_si256(group, bit), zero);
            const __m256i data = _mm256_loadu_si256((const __m256i *)source);
            _mm256_storeu_si256((__m256i *)image, _mm256_add_epi64(data, _mm256_andnot_si256(none, address)));
            address = _mm256_add_epi64(address, stride);
            source += 32;
            image += 4;
            bits >>= 4;
        }
    }

    // The last bitmap word may describe less than 512 writable bytes.
    const size_t tail = bytes % 512;
    if (tail) {
        memcpy(image, source, tail);
        rebase(image, msync_startup_bitmap + full, 1);
    }
}
#endif

static void materialize(const void *stream)
{
    const struct startup_layout *layout = &msync_startup_header;
    int32_t displacement;

    // The Native AOT producer and startup packer share the same destination.
    // Only aligned absolute pointers still depend on the process load address.
    memcpy(&displacement, stream, sizeof(displacement));
    uint64_t *image = (uint64_t *)((uintptr_t)stream + (intptr_t)displacement);
    struct startup_receipt state = {
        .image_bytes = layout->image_bytes, .bitmap_words = layout->bitmap_words,
        .pointer_sites = layout->pointer_sites, .stream_commands = layout->stream_commands
    };

#if defined(__x86_64__)
    __builtin_cpu_init();
    if (__builtin_cpu_supports("avx2")) {
        const uint64_t start = monotonic_ns();
        copy_rebased(image, layout->image_bytes);
        state.materialize_ns = elapsed(start, monotonic_ns());
        state.relocation_lanes = 4;
        receipt = state;
        return;
    }
#endif

    const uint64_t started = monotonic_ns();
    memcpy(image, msync_startup_image, layout->image_bytes);
    const uint64_t copied = monotonic_ns();
    rebase(image, msync_startup_bitmap, layout->bitmap_words);
    state.rebase_ns = elapsed(copied, monotonic_ns());
    state.copy_ns = elapsed(started, copied);
    receipt = state;
}

void *__wrap_RhpGetModuleSection(void *handle, int id, int *length)
{
    if (id != DehydratedData)
        return __real_RhpGetModuleSection(handle, id, length);

    void *section = __real_RhpGetModuleSection(handle, id, length);
    if (!section)
        return NULL;
    if (msync_startup_header.magic != UINT64_C(0x315452415453534D)) {
        static const char message[] =
            "msync: MSYNCSTARTUP003: missing packed startup data in the CLI executable; rebuild or reinstall msync\n";
        const ssize_t ignored = write(STDERR_FILENO, message, sizeof(message) - 1);
        (void)ignored;
        _exit(1);
    }

    materialize(section);
    *length = 0;
    return NULL;
}

void msync_native_startup_receipt(struct startup_receipt *out)
{
    *out = receipt;
}

void msync_native_startup_release(int measure, struct startup_release *out)
{
    const uintptr_t mask = (uintptr_t)getpagesize() - 1;
    const uintptr_t image = (uintptr_t)msync_startup_image;
    const uintptr_t first = (image + mask) & ~mask;
    const uintptr_t end = (image + msync_startup_header.image_bytes) & ~mask;
    *out = (struct startup_release){0};
    if (first >= end)
        return;

    // The rebased copy has a different lifetime. Do not advise pages shared
    // with the reservation's header, the bitmap or neighboring ELF data.
    const size_t bytes = end - first;
    const uint64_t start = measure ? monotonic_ns() : 0;
    const int error = madvise((void *)first, bytes, MADV_DONTNEED) == 0 ? 0 : errno;
    *out = (struct startup_release){bytes, measure ? elapsed(start, monotonic_ns()) : 0, error};
}
