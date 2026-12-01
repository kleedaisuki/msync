#define _POSIX_C_SOURCE 200809L
#include <errno.h>
#include <signal.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

#define STRINGIFY_VERSION_(value) #value
#define STRINGIFY_VERSION(value) STRINGIFY_VERSION_(value)

extern int __real_main(int argc, char **argv);

static int version_only(int argc, char **argv)
{
    int version = 0;

    if (argc < 2 || argc > 4)
        return 0;
    for (int i = 1; i < argc; ++i) {
        const char *arg = argv[i];
        if (!strcmp(arg, "--version") || !strcmp(arg, "-V"))
            version = 1;
        else if (strcmp(arg, "--no-config") && strcmp(arg, "--no-telemetry"))
            return 0;
    }
    return version;
}

int __wrap_main(int argc, char **argv)
{
    static const char version[] = "msync " STRINGIFY_VERSION(MSYNC_VERSION) "\n";
    struct sigaction action = {0}, previous;
    struct stat stream;
    ssize_t written;

    if (!version_only(argc, argv))
        return __real_main(argc, argv);

    // A pipe write of this size cannot leave a partial version line before
    // delegating an output failure to the managed command's diagnostics.
    if (fstat(STDOUT_FILENO, &stream) != 0 || !S_ISFIFO(stream.st_mode))
        return __real_main(argc, argv);

    action.sa_handler = SIG_IGN;
    sigemptyset(&action.sa_mask);
    if (sigaction(SIGPIPE, &action, &previous) != 0)
        return __real_main(argc, argv);

    do {
        written = write(STDOUT_FILENO, version, sizeof(version) - 1);
    } while (written < 0 && errno == EINTR);
    if (written == sizeof(version) - 1)
        return 0;

    sigaction(SIGPIPE, &previous, NULL);
    return __real_main(argc, argv);
}
