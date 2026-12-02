#include <signal.h>
#include <stdio.h>
#include <sys/prctl.h>
#include <unistd.h>

#undef main
int byedpi_main(int argc, char **argv);

int main(int argc, char **argv) {
    pid_t parent = getppid();
    /* A crashed Android service must not leave the SOCKS engine alive. */
    if (parent == 1 || prctl(PR_SET_PDEATHSIG, SIGKILL) || getppid() != parent)
        return 1;
    if (!freopen("/dev/null", "w", stdout) || !freopen("/dev/null", "w", stderr))
        return 1;
    return byedpi_main(argc, argv);
}
