# FileHub.OracleObjectStorage

[![NuGet](https://img.shields.io/nuget/v/FileHub.OracleObjectStorage.svg)](https://www.nuget.org/packages/FileHub.OracleObjectStorage)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/gustavorviana/FileHub/blob/main/LICENSE.txt)

Oracle Cloud Object Storage driver for [FileHub](https://www.nuget.org/packages/FileHub) — exposes any OCI Object Storage bucket as an `IFileHub` with the same API as the Local and Memory drivers.

> **Heads up:** FileHub is a young library. The API is stabilizing but rough edges are likely — bug reports, feedback, and PRs are very welcome on the [issue tracker](https://github.com/gustavorviana/FileHub/issues).

## Install

```bash
dotnet add package FileHub.OracleObjectStorage
```

## Quick start

```csharp
using FileHub.OracleObjectStorage;

using var hub = OracleObjectStorageFileHub.Create(
    OracleObjectStorageHubOptions.FromConfigFile(bucketName: "reports", rootPath: "archive/2026"));

hub.Root.CreateFile("q1.pdf").SetBytes(bytes);
```

Always `using` or register as a singleton — the hub owns the SDK HTTP client by default.

## Construction

`Create(OracleObjectStorageHubOptions)` (or `CreateAsync` under a `SynchronizationContext`) builds the hub. Pick the strategy via a typed factory on `OracleObjectStorageHubOptions`:

- `OracleObjectStorageHubOptions.FromConfigFile(...)` — reads `~/.oci/config` (or a custom path).
- `OracleObjectStorageHubOptions.FromProvider(...)` — explicit `IAuthenticationDetailsProvider` (instance / resource principals, custom).
- `OracleObjectStorageHubOptions.FromClient(...)` — reuse an existing `ObjectStorageClient`. Caller owns it.

## Features

- Server-side `Rename` / `CopyTo` / `MoveTo` (same-region and cross-region).
- Pre-authenticated read URLs (`IUrlAccessible`).
- Mutable, dirty-tracked metadata applied on the next write/copy.
- Lazy stubs — `OpenFile(name, createIfNotExists: true)` and nested-path `CreateFile("a/b/c.txt")` minimize round-trips.
- Directory copies with progress over the whole tree (`DirectoryCopyOptions.Progress`). **This costs more requests:** to know the total, the prefix is listed one more time before the copy starts (one listing per directory when the copy goes to another driver or account). With `Progress` the status of each copy is also asked for more often while it runs, and the count moves inside each object as the service reports it. Without `Progress` no extra request is made.

## Documentation

Full driver reference on the [wiki](https://github.com/gustavorviana/FileHub/wiki/Driver-Oracle-Object-Storage).

## License

MIT — see [LICENSE.txt](https://github.com/gustavorviana/FileHub/blob/main/LICENSE.txt).
