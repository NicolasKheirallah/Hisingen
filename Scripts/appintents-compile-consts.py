#!/usr/bin/env python3
"""Compile the Hisingen module for constant-value extraction only.

Expands SwiftPM driver commands to frontend invocations when needed, strips the per-file inputs
and outputs, and adds the constant-value flags. Objects land in a temporary directory; the values
are the product, and the build already has its own objects.
"""

import argparse
import pathlib
import subprocess
import sys

# Constant extraction needs the protocols whose conformances carry discoverable metadata. These are
# the App Intents ones the processor reads; adding more only costs compile time.
PROTOCOLS = '["AppIntent","AppShortcutsProvider","SetFocusFilterIntent","AppEntity","AppEnum","EntityQuery","EntityStringQuery"]'

# Per-file inputs and outputs that do not belong in a whole-module run, and the index flags that
# would demand one index output per source file.
DROP_WITH_VALUE = {
    "-primary-file", "-filelist", "-supplementary-output-file-map",
    "-emit-dependencies-path", "-emit-reference-dependencies-path",
    "-serialize-diagnostics-path", "-o",
    "-output-filelist", "-supplementary-output-file-map",
    "-index-store-path", "-index-unit-output-path",
}
DROP_FLAG = {"-frontend", "-c", "-index-system-modules", "-index-ignore-system-modules"}


def module_sources(argv: list[str]) -> list[str]:
    """The module's own sources, read from the `@file` lists on the captured compile command.

    A directory under the module path can belong to another SwiftPM target (Domain and Support are
    libraries the app target excludes), so walking the directory would compile their files into
    this module twice. SwiftPM already names exactly this module's sources in its file list.
    """
    sources: list[str] = []
    for arg in argv:
        if not arg.startswith("@"):
            continue
        try:
            lines = pathlib.Path(arg[1:]).read_text().splitlines()
        except OSError:
            continue
        sources.extend(line.strip().strip('"') for line in lines if line.strip().endswith(".swift"))
    return sorted(set(sources))


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--command", required=True)
    parser.add_argument("--protocols", required=True)
    parser.add_argument("--const-values", required=True)
    parser.add_argument("--object-output", required=True)
    parser.add_argument("--source-list", required=True)
    parser.add_argument("--root", required=True)
    parser.add_argument("--source-directory", default="Sources/Hisingen",
                        help="module source directory, relative to the repository root")
    args = parser.parse_args()

    import shlex

    argv = shlex.split(args.command)
    if not argv:
        print("empty compile command", file=sys.stderr)
        return 1

    expanded_driver = False
    if pathlib.Path(argv[0]).name == "swiftc":
        module_name = None
        if "-module-name" in argv:
            module_index = argv.index("-module-name") + 1
            if module_index < len(argv):
                module_name = argv[module_index]
        dry_run = subprocess.run(
            [argv[0], "-###", *argv[1:]],
            cwd=args.root,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
        )
        if dry_run.returncode != 0:
            print("swiftc command expansion failed", file=sys.stderr)
            print("\n".join(dry_run.stdout.splitlines()[-20:]), file=sys.stderr)
            return 1
        for line in dry_run.stdout.splitlines():
            try:
                candidate = shlex.split(line)
            except ValueError:
                continue
            if not candidate or pathlib.Path(candidate[0]).name != "swift-frontend":
                continue
            if module_name and (
                "-module-name" not in candidate
                or candidate.index("-module-name") + 1 >= len(candidate)
                or candidate[candidate.index("-module-name") + 1] != module_name
            ):
                continue
            argv = candidate
            expanded_driver = True
            break
        if not expanded_driver:
            print("swiftc command expansion produced no module frontend command", file=sys.stderr)
            return 1

    flags = []
    index = 1
    while index < len(argv):
        arg = argv[index]
        if arg in DROP_WITH_VALUE:
            index += 2
            continue
        if arg in DROP_FLAG:
            index += 1
            continue
        if arg.startswith("@"):
            index += 1
            continue
        # Small targets spell their sources out on the command line. The replay supplies its own
        # -filelist, so leaving them in would compile every file twice.
        if arg.endswith(".swift") and not arg.startswith("-"):
            index += 1
            continue
        # Direct frontend commands can drop optimization. Driver-expanded commands keep their
        # original -O because their frontend environment cannot resolve SwiftOnoneSupport.
        flags.append("-Onone" if arg == "-O" and not expanded_driver else arg)
        index += 1

    root = pathlib.Path(args.root)
    sources = module_sources(shlex.split(args.command))
    if not sources:
        sources = sorted(str(p) for p in (root / args.source_directory).rglob("*.swift"))
    if not sources:
        print(f"no sources found under {args.source_directory}", file=sys.stderr)
        return 1

    protocols = pathlib.Path(args.protocols)
    protocols.write_text(PROTOCOLS + "\n")

    # SwiftPM compiles the release module in batch mode: one invocation, N sources, N objects.
    # Staying in that shape is what keeps this compile faithful to the real build; the constant
    # flags are the only addition, and the objects land in the throwaway work directory.
    source_list = pathlib.Path(args.source_list)
    source_list.write_text("\n".join(sources) + "\n")
    objects = pathlib.Path(args.object_output)
    objects.mkdir(parents=True, exist_ok=True)
    output_list = objects / "outputs.txt"
    output_list.write_text(
        "\n".join(str(objects / f"{index:04d}.o") for index in range(len(sources))) + "\n"
    )

    command = argv[0:1] + flags + [
        "-c",
        "-const-gather-protocols-file", str(protocols),
        "-emit-const-values-path", args.const_values,
        "-filelist", str(source_list),
        "-output-filelist", str(output_list),
    ]

    result = subprocess.run(command, cwd=root, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, text=True)
    if result.returncode != 0:
        print("const-value compile failed", file=sys.stderr)
        print("\n".join(result.stdout.splitlines()[-20:]), file=sys.stderr)
        return 1

    const_values = pathlib.Path(args.const_values)
    if not const_values.exists():
        print("the compiler wrote no const values", file=sys.stderr)
        return 1

    pathlib.Path(args.source_list).write_text("\n".join(sources) + "\n")
    pathlib.Path(str(const_values) + ".list").write_text(str(const_values) + "\n")
    print(f"appintents: const values for {len(sources)} sources")
    return 0


if __name__ == "__main__":
    sys.exit(main())
