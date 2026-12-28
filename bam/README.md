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
bam mcp login --server=https://dev.bambot.net/mcp --scope="mcp:read mcp:write"
bam mcp call --tool=file_write --args='{"path":"demo.txt","content":"hi"}'
```

calls a tool that changes things. Write tools need the `mcp:write` scope, so sign in with `--scope="mcp:read mcp:write"` first; the default sign-in asks for `mcp:read` only.

A call that needs your approval opens the approval page in your browser, once, and prints its address in case no browser opens (a server that sends a different page later gets it shown too, up to three pages per call; past that the call is declined). Approve or deny it there with your passkey. `bam` waits and checks back by itself, and prints the tool's result when the call is approved, so you never run the command twice. It says now and then that it's still waiting. If the call is denied, declined, not answered in time, ended by a server restart, or already ran, `bam` prints that once and exits non-zero; nothing runs twice. A call that touches production shows no link: it waits for the owner's approval, and `bam` says so. Ctrl+C while it waits asks the server to cancel the call and stops; the tool may already have run by then (an approved call can run just before its answer arrives), so `bam` says so rather than claiming it didn't, and the server decides. A tool that ran and failed is reported as the tool's error, never as an approval's ending. `bam` stops sending new rounds after about six minutes, however often the server asks it to slow down, and asks the server to cancel the approval when it does; a round already in flight can run past that, up to its own request timeout.

`bam` only opens or prints an approval link that is https on the MCP server's own host; any other address is refused and the call stops. It speaks MCP 2026-07-28 and still works with servers on 2025-11-25; on those it never sends a call a second time, so Ctrl+C there stops the held call and tells the server, and the server ends the approval in its own time.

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
