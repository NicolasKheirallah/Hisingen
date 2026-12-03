#!/usr/bin/env python3
"""Print a SwiftPM module's compile command from a verbose build log.

The release configuration builds a module whole, in one Swift compiler-driver call, so that is
the command to extend. Debug builds compile per file; the `-primary-file` form is accepted as a
fallback so the script keeps working when someone runs it against a debug build.

Usage: appintents-capture-flags.py BUILD_LOG MODULE SOURCE_DIRECTORY
"""

import pathlib
import shlex
import sys


def main() -> int:
    if len(sys.argv) != 4:
        print("usage: appintents-capture-flags.py BUILD_LOG MODULE SOURCE_DIRECTORY",
              file=sys.stderr)
        return 2
    log_path, module, source_directory = sys.argv[1:]
    log = pathlib.Path(log_path)
    try:
        lines = log.read_text(errors="replace").splitlines()
    except OSError as error:
        print(f"cannot read {log}: {error}", file=sys.stderr)
        return 1

    def module_compile_command(line: str) -> str | None:
        command = line.strip()
        if command.startswith(("builtin-SwiftDriver -- ", "builtin-Swift-Compilation -- ")):
            command = command.split(" -- ", 1)[1].lstrip()
        try:
            argv = shlex.split(command)
        except ValueError:
            return None
        if not argv or pathlib.Path(argv[0]).name not in {"swiftc", "swift-frontend"}:
            return None
        if not any(arg == "-module-name" and next_arg == module
                   for arg, next_arg in zip(argv, argv[1:])):
            return None
        return command

    def has_source_file_list(command: str) -> bool:
        try:
            argv = shlex.split(command)
        except ValueError:
            return False
        return "-filelist" in argv or any(arg.startswith("@") for arg in argv)

    # Whole-module first: it carries every source in one invocation and names them through a
    # file list, so the source directory itself does not appear on the command line.
    for line in lines:
        command = module_compile_command(line)
        if command and has_source_file_list(command) and source_directory not in command:
            print(command)
            return 0
    # Small targets compile whole with the sources spelled out on the command line instead of a
    # file list; that is still one invocation, so it is the same command to extend.
    for line in lines:
        command = module_compile_command(line)
        if (command and " -c " in f" {command} "
                and f"{source_directory}/" in command and "-primary-file" not in command):
            print(command)
            return 0
    for line in lines:
        command = module_compile_command(line)
        if command and "-primary-file" in command and f"{source_directory}/" in command:
            print(command)
            return 0
    print(f"no {module} module compile command found in the build log", file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main())
