#include <dlfcn.h>
#include <stdio.h>
#include <stdlib.h>

int main(int argc, char **argv) {
    if (argc < 2) return EXIT_FAILURE;
    void *bundle = dlopen(argv[1], RTLD_NOW | RTLD_FIRST);
    int (*run)(int, char **) = bundle ? dlsym(bundle, "main") : NULL;
    if (!run) {
        fprintf(stderr, "Cannot start Swift Testing: %s\n", dlerror());
        return EXIT_FAILURE;
    }
    return run(argc, argv);
}
