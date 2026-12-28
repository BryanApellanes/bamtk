# bam-toolkit

`bam` is the command line for the Bam toolkit (bamtk), a .NET framework for building distributed applications. One install gives you the toolkit's code generators, its MCP client and its catalog checks, and runs the toolkit's other tools.

Documentation: [bam-toolkit.sh](https://bam-toolkit.sh)

## Install

You need the .NET 10 SDK.

```
dotnet tool install --global bam-toolkit
```

Update with `dotnet tool update --global bam-toolkit`. To build it from source instead, see [Build from source](https://github.com/BryanApellanes/bamtk/blob/bamtk/bam/INTERNALS.md#build-from-source).

## First commands

```
bam --help
```

lists every command with its subcommands. `bam <command> --help` lists one command's.

```
bam generate service-client-init
```

writes a starter config, `BamServiceClientGenerationConfig.yaml`, to the current folder. Set its `AssemblyPath` to your compiled service assembly and its `ServiceTypeName` to the service's fully-qualified type name, then generate a typed service client from it (pass `--config` a full path):

```
bam generate ServiceClient --config "$PWD/BamServiceClientGenerationConfig.yaml"
```

```
bam catalog check --file=catalog/catalog.json
```

says whether a catalog file is sound and lists every problem it finds.

```
bam mcp login --server=https://bambot.net/mcp
bam mcp tools
```

signs you in to an MCP server and lists its tools.

```
bam --version
bam license
bam license --third-party | more
bam license --third-party --path
```

`bam --version` prints the version, the copyright line and the no-warranty notice. `bam license` prints the LICENSE file shipped in the package, and `bam license --third-party` the notices for the third-party libraries it ships (`THIRD-PARTY-NOTICES.txt`, which is long, so page it or redirect it to a file). Both write the files as shipped to standard output. `--path`, with or without `--third-party`, prints the file's full path instead. If a file is missing, bam names it and exits 1.

## More

- [bam-toolkit.sh](https://bam-toolkit.sh): guides and reference.
- [Source and issues](https://github.com/BryanApellanes/bamtk).
- [Changes](https://github.com/BryanApellanes/bamtk/blob/bamtk/bam/CHANGELOG.md).
- [How the CLI works](https://github.com/BryanApellanes/bamtk/blob/bamtk/bam/INTERNALS.md), for contributors.

## License

Copyright (C) 2015-2026 Bryan Apellanes

bam-toolkit is licensed under the GNU General Public License, version 3 or (at your option) any later version (GPL-3.0-or-later). The license adds a permission under GPL section 7 for the database drivers it names: Microsoft.Data.SqlClient and Microsoft.Data.SqlClient.SNI.runtime, Npgsql, System.Data.SQLite, MySql.Data, Oracle.ManagedDataAccess.Core, and FirebirdSql.Data.FirebirdClient. See [LICENSE](https://github.com/BryanApellanes/bamtk/blob/bamtk/LICENSE) for the full terms; the LICENSE file is also in the package, and `bam license` prints it. The third-party packages bundled in the tool, with each one's license and notice texts, are listed in [THIRD-PARTY-NOTICES.txt](https://github.com/BryanApellanes/bamtk/blob/bamtk/bam/THIRD-PARTY-NOTICES.txt), also at the package root.
