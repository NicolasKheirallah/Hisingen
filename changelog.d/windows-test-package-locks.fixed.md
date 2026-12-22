- **Windows tests restore against the bumped 11.0.1 packages again.** The test projects'
  NuGet lock files now match the central package versions for Microsoft.Data.Sqlite and
  Microsoft.Extensions.Http, so the Windows locked-mode restore no longer fails with NU1004.
