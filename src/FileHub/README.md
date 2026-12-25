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

// A directory has its own options class:
directory.CopyTo(target, "copy", new LocalDirectoryCopyOptions { Metadata = CopyMetadata.All });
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
- In a directory copy the choice applies to the files. The directories of the copy are created as new ones and do not take the times, permissions or access control of the ones they were copied from.

## Copying a directory with progress

Every driver takes `DirectoryCopyOptions` in `DirectoryEntry.CopyTo` / `CopyToAsync`: `Overwrite` (merge into a directory that already exists) and `Progress`.

```csharp
var progress = new Progress<TransferStatus>(s => Console.Write($"\r{s.PercentComplete}%"));

await directory.CopyToAsync(target, "copy", new DirectoryCopyOptions { Overwrite = true, Progress = progress }, cancellationToken);
```

> **Progress can cost more.** Without `Progress`, a directory is copied the way its driver copies it by default. With `Progress`, the driver first lists the whole directory one more time to know the total. A storage service that charges per request (Amazon S3, Oracle Object Storage) charges for those requests, and on a large directory they delay the start of the copy. Set `Progress` when it is going to be shown; leave it unset otherwise.

| Source | What `Progress` adds |
|---|---|
| Amazon S3, Oracle Object Storage (copy inside the same account) | one more listing of the prefix; on S3, one `LIST` request per thousand objects; on OCI the status of each copy is also asked for more often while it runs |
| Amazon S3, Oracle Object Storage (copy to another driver or account) | one more listing of each directory of the tree |
| FTP | one more listing of each directory of the tree; no charge, more round trips |
| Local, memory | the directory listings are read once more; no requests |

- The reports are about the whole directory, subdirectories included: bytes copied so far out of the bytes of every file.
- The total is measured before the copy starts. Without a `Progress` nothing is measured, and the copy makes the same requests as the overload that takes `overwrite`.
- The total is the size the directory had when the copy started. When files change during the copy the reports follow what is being copied, and the last one always has the two numbers equal.
- **Progress inside a file** depends on who copies. When the bytes pass through your process (Local, FTP, a copy to another driver) the count moves chunk by chunk. When the storage service makes the copy itself (same account):
  - **Oracle Object Storage:** the count moves inside each file, as the service reports how far its copy is.
  - **Amazon S3:** not supported. S3 does not report how far a copy is, so the count moves once per file, when that file is done. A directory of a few large files shows long pauses and then jumps. It is not an error. The same holds for the copy of a single file: one report, at the end.
- Canceling stops the copy where it is. The files already copied stay in the destination: a directory copy is not undone.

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
