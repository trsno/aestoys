# File Converter in aestoys

Vendored from https://github.com/trsno/FileConverter, branch `dotnet-port` (commit 05213e3),
a .NET 10 port of https://github.com/Tichau/FileConverter (GPL-3.0, see LICENSE.md) with upstream fixes and pull requests.
Make changes in that fork, then refresh this copy:

    git -C /c/Users/akifa/FileConverter archive dotnet-port Application Middleware LICENSE.md README.md CHANGELOG.md nuget.config | tar -x -C Native/FileConverter --exclude=Middleware/ffmpeg/ffmpeg.exe

- `dotnet publish` of aestoys builds it (target PublishFileConverter in aestoys.csproj) into `fileconverter\`; the net48
  Explorer extension goes to `fileconverter\ext\<DLL hash>\`, because Explorer keeps a loaded DLL open.
- aestoys (Features/Tools/FileConverterTool.cs) registers the extension per user (HKCU) and sets
  `HKCU\Software\FileConverter\Path`; no RegAsm, no admin. Settings stay in `%LOCALAPPDATA%\FileConverter`.
- The upgrade check is off when `aestoys.exe` is in the parent folder.
- ffmpeg.exe is not in this copy (git-ignored): aestoys downloads the latest gyan.dev "essentials" release into
  `fileconverter\` when missing, checks weekly, and the Utilities page has an Update ffmpeg button.
