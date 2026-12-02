- **Development archives publish with locked restore again.** Passing an explicit `-r` RID to
  `dotnet publish` changed the runtime identifiers of referenced projects and failed locked
  restore with NU1004. The script now lets `Hisingen.App.csproj` derive the RID from
  `-p:Platform`, so x64 and ARM64 archives build without changing the lock files.
