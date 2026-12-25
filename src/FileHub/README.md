# FileHub

[![NuGet](https://img.shields.io/nuget/v/FileHub.svg)](https://www.nuget.org/packages/FileHub)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/gustavorviana/FileHub/blob/main/LICENSE.txt)

Core package for **FileHub** — a .NET storage abstraction. One API (`IFileHub` → `DirectoryEntry` → `FileEntry`) over local disk, in-memory, and cloud object storage. Swap the driver, keep the code.

> **Heads up:** FileHub is a young library. The API is stabilizing but rough edges are likely — bug reports, feedback, and PRs are very welcome on the [issue tracker](https://github.com/gustavorviana/FileHub/issues).

## Install

```bash
dotnet add package FileHub
```

## What's in this package

- The `IFileHub`, `DirectoryEntry`, `FileEntry` types and exceptions.
- **Local driver** (`FileHub.Local.LocalFileHub`) — wraps `System.IO`. Its `*Async` methods never block the calling (e.g. UI) thread: file-system calls run on the thread pool and streams use overlapped I/O.
- **Memory driver** (`FileHub.Memory.MemoryFileHub`) — in-process, no I/O. Great for tests.
- Sync + async on the same types. Async is the source of truth; sync delegates (the Local driver implements sync natively).
- Sandboxed by default — every hub has a root. `..`, absolute paths and symlink escapes are rejected.
- `AsReadOnly()` wrappers for files and directories.
- Multi-targets `netstandard2.0;net8.0`. Zero external dependencies.

## Quick start

```csharp
using FileHub.Local;

var hub = new LocalFileHub(@"C:\data");        // or: new MemoryFileHub();
var file = hub.Root.CreateFile("hello.txt");
file.SetText("hi");

Console.WriteLine(file.ReadAllText());
```

## Choosing what a Local copy carries

A copy between two Local locations carries, by default, what the system's own copy carries: on Windows the write time, the attributes and the alternate data streams; on Linux the write time and the permission bits; on macOS all a file has. To carry the same thing everywhere, say what:

```csharp
using FileHub.Local;

// For every copy of this hub's files (file copies, directory copies, moves that have to copy):
var hub = new LocalFileHub(@"C:\data", new LocalHubOptions { CopyMetadata = CopyMetadata.All });

// Or for one call:
file.CopyTo(target, "copy.txt", new LocalCopyOptions
{
    Overwrite = true,
    Metadata = CopyMetadata.Timestamps | CopyMetadata.Permissions,
});
```

| `CopyMetadata` | Windows | Linux | macOS |
|---|---|---|---|
| `Timestamps` | last write time | last write time | last write time |
| `Permissions` | read-only, hidden, system | permission bits | permission bits |
| `ExtendedAttributes` | alternate data streams | `user.*` attributes | extended attributes |
| `AccessControl` | the file's own entries (not the inherited ones) | POSIX access ACL | access control list |

- A value is a guarantee. A copy that cannot carry what was named fails with `FileHubException` and leaves no copy behind; a value the system cannot honor at all is refused with `NotSupportedException` before anything changes. Outside Windows, choosing a value needs the `net8.0` build.
- A move inside one volume is a rename and keeps all the file has; the choice applies when the move has to copy.
- Other destinations (S3, FTP, memory) take `Overwrite` and `Progress` and ignore `Metadata`.
- Directory copies have no per-call options: they use the hub's `CopyMetadata`.

## Other drivers

| Backend | Package |
|---|---|
| Amazon S3 | [`FileHub.AmazonS3`](https://www.nuget.org/packages/FileHub.AmazonS3) |
| Oracle Cloud Object Storage | [`FileHub.OracleObjectStorage`](https://www.nuget.org/packages/FileHub.OracleObjectStorage) |
| FTP / FTPS | [`FileHub.Ftp`](https://www.nuget.org/packages/FileHub.Ftp) |
| DI integration | [`FileHub.DependencyInjection`](https://www.nuget.org/packages/FileHub.DependencyInjection) |

## Documentation

Full docs and driver guides live in the [project wiki](https://github.com/gustavorviana/FileHub/wiki).

## License

MIT — see [LICENSE.txt](https://github.com/gustavorviana/FileHub/blob/main/LICENSE.txt).
