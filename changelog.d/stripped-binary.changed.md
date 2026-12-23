- **The app takes up less space.** The build removes a symbol table that only a debugger uses,
  which was more than half of the main program file. Each release keeps its debug symbols as a
  build artifact for 90 days, so crash reports can still be read.
