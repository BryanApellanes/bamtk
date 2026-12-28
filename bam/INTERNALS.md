# bam internals

How the `bam` CLI is put together, for people working on it in bamtk. The user-facing readme, which is also the
package's nuget.org page, is [README.md](README.md).

## Overview

The `bam` project is a .NET 10 console application that serves as the primary command-line interface for the Bam framework. It bootstraps a service registry, wires up command parsing and brokering infrastructure, and delegates execution to `BamCommandContext.Main`. The CLI supports both interactive menu-driven commands (via `ConsoleMenuContainer`) and process-based external tool invocation.

The application uses a composite command resolution strategy: it merges menu commands (defined via `[ConsoleCommand]` attributes) with process commands (executables discovered on disk, including a `.bam/tools` directory). This allows users to extend the CLI by dropping executables into the tools folder without modifying source code.

The project packs as the .NET tool `bam-toolkit`, whose command is `bam`.

## Build from source

Build and pack it, and install it from that local feed only (`--source` replaces every other package source, so nothing can come from nuget.org):

```
dotnet build bam/bam.csproj -c Release
dotnet pack bam/bam.csproj -c Release --no-build -o ./feed
dotnet tool install --global bam-toolkit --version 2.0.0 --source ./feed
```

`bam.csproj` doesn't pack on build (`GeneratePackageOnBuild` is off), so a pack always follows a Release build. `bash bam/scripts/test-tool-install.sh` builds and packs the tool, checks the package holds no build-machine paths, installs it into an empty tool path and runs one command from each group.

## Releases

`<Version>` in `bam.csproj` is the package's only version, and `bam/CHANGELOG.md` has a section for each release. `.github/workflows/nuget-publish.yml` publishes to nuget.org from a `bam-toolkit-v<version>` tag on `bamtk` (bamtk#274). It refuses a tag that doesn't equal `<Version>`, that has no `## <version>` changelog section, or whose `nuget` environment doesn't require a reviewer and admit only `bam-toolkit-v*` tags. It then runs `tool-install.yml` as its test job and, once the run is approved in the `nuget` environment, pushes exactly the package that job installed, checked by its SHA-256. The push uses nuget.org trusted publishing, so no API key is stored.

## Help

`bam`, `bam --help` and `bam help` list every command with its subcommands, then the external tools found in the toolkit directory. `bam <command>`, `bam <command> --help`, `bam help <command>` and `bam <command> <subcommand> --help` list one command's subcommands. An unknown command prints the listing and exits 1. `CommandHelp` builds the listing from the same menus the broker loads.

## Key Classes

| Class | Description |
|-------|-------------|
| `Program` | Entry point. Configures the `ServiceRegistry` with command infrastructure bindings and calls `BamCommandContext.Main`. |
| `CompositeCommandBroker` | A `CommandBroker` that resolves commands from multiple sources (menus and processes) via `CompositeCommandContextResolver`. |
| `CompositeCommandContextResolver` | Aggregates `MenuCommandContextResolver` and `ProcessCommandContextResolver` to load command contexts from both interactive menus and external executables. |
| `CompositeCommandRunner` | Intended to run brokered commands from composite sources. **Not yet implemented.** |
| `CommandHelp` / `HelpAnswer` | Answer `bam`, `bam --help`, `bam <command>` and `bam <command> --help` with the commands bam can run; every other invocation goes to the broker. |
| `ToolsProcessCommandContextResolver` | Extends `ProcessCommandContextResolver` to search `.bam/tools` alongside default directories for executable commands. |
| `GenerateMenuContainer` | The `generate` menu: `service-client` and `decorator` commands, each with an `-init` companion that writes a starter config. |
| `GenerateServiceClientCommand` / `GenerateDecoratorCommand` | The console-independent actions behind the `generate` commands. Each validates its config, loads the target assembly and drives the matching `bam.generators` generator. |
| `McpMenuContainer` / `McpCommand` / `McpCredentialStore` | The `mcp` menu: `login`, `tools`, `call` and `logout`. `McpCommand` does the work, and `McpCredentialStore` keeps each server's client id, DPoP key and refresh token under `~/.bam/mcp`, with a per-server lock. |
| `DeskMenuContainer` / `DeskKeys` / `DeskKeyEntry` / `DeskLevel` | The `desk` menu: `key create` and `key show`. `DeskKeys` makes a lane's owner-desk signing key (bam.protocol `ActorKeys`, kept with `FileNamedKeyStorage` in a folder per level under `~/.bam/desk/keys`), and `DeskKeyEntry` is its entry for a level's lanes file. |
| `DeskApi` / `DeskLaneCommands` / `DeskWatch` / `DeskPlace` | The `desk` menu's lane commands (bamtk#450). `DeskApi` signs every request to the desk's lane API with the lane's key as a version 2 proof (bam.protocol `ActorAuthRequestDecorator`); `DeskLaneCommands` posts and reads; `DeskWatch` follows the event stream and resumes; `DeskPlace` keeps each level's address and read cursors under `~/.bam/desk/levels/<level>`. |
| `SavedScripts` / `DeskScriptRunner` | `script save` and `run`: scripts saved on the owner's PC with their records, checked by SHA-256 and run, after a y, exactly as checked, on the PC or over its own `ssh` (bam.command `ProcessCommandRunner`). |

## Dependencies

### Project References
- `bam.base` -- core framework primitives (`BamProfile`, `ServiceRegistry`, etc.)
- `bam.command` -- command brokering, parsing, and execution infrastructure (`BamCommandContext`, `CommandBroker`, `ProcessCommandContextResolver`, etc.)
- `bam.generators.client` -- the service-client generator behind `bam generate service-client`
- `bam.generators.decorators` -- the decorator generator behind `bam generate decorator`
- `bam.catalog` -- the catalog model and rules behind `bam catalog check`
- `bam.protocol.client` -- the OAuth and MCP client behind `bam mcp`

### Package References
None (relies solely on project references).

## Usage Examples

### Running the CLI
```bash
dotnet run --project bam/bam.csproj -- <command> [arguments]
```

### Generating code
The `generate` menu holds the code-generation commands. Each reads its input from a `--config` YAML or JSON file, and each has an `-init` companion that writes a starter config to the current directory.

```bash
bam generate service-client-init    # writes ./BamServiceClientGenerationConfig.yaml
bam generate ServiceClient --config /full/path/to/BamServiceClientGenerationConfig.yaml

bam generate decorator-init         # writes ./BamDecoratorGenerationConfig.yaml
bam generate Decorator --config /full/path/to/BamDecoratorGenerationConfig.yaml
```

Pass `--config` a full path. A relative one is resolved against `~/.bam/data/arguments`, not the current directory. Paths *inside* the config (`AssemblyPath`, `ImplementationAssemblyPath`, `OutputDirectory`, and the decorator config's `ProbeDirectories` and `TemplateDirectory`) are different: they resolve against the current directory, not the config file's location. Run the command from the directory the starter's `./` paths assume, or make them absolute. Re-running an `-init` command overwrites the config it wrote.

`Decorator` writes one `{ImplementationName}Decorator.cs` per service: a typed decorator for a service interface plus the extension methods for subscribing handlers to it. See `submodules/bam.generators/bam.generators.decorators/README.md`.

A config names its services three ways, and a run generates all of them: the single `InterfaceTypeName` / `ImplementationTypeName` pair, a `Services` list (one `Interface` and optional `Implementation` per entry, each with its own `AssemblyPath` when it is not the top-level one), and `Discover`, which pairs every public interface in an assembly (optionally under a `Namespace`) with its single public implementation. A service without an implementation is decorated from the interface alone (`I{Service}Decorator`), and so is a discovered interface with no or several implementations when `Discover.InterfaceOnly` is set. The command prints every file written and every service it skipped with the reason (a type that was not found, a pair the generator rejects, a dependency it could not load, a decorator named like one already written), continues past the skips, and exits non-zero only when nothing was written. Set `FailOnSkip: true` to fail a run that skipped anything, after the full report is printed (the files written stay on disk), so a build notices one mistyped service. What `Discover` passes over counts as a skip too (an interface with no or several implementations, a namespace with no interface), so narrow it with `Namespace` or set `InterfaceOnly` before turning `FailOnSkip` on. A named assembly, probe directory or template directory that does not exist stops the run before anything is written. `Discover` passes over an interface a `Services` entry or the single pair already names, and never counts a generated decorator as an implementation, so the same config can be run again after its output is compiled into the assembly it scans. `ProbeDirectories` lists directories to search for dependencies that are not next to the assemblies (a dependency beside the assembly that needs it always wins, over a probe directory and over another service's directory; the process still holds one assembly per name, so two services that each carry their own build of a same-named dependency belong in separate runs); `TemplateDirectory` points at Handlebars templates that override the built-in ones; `RegistryExtensions: false` generates decorators for hosts on another container.

### Calling an MCP server's tools
The `mcp` menu signs you in to an MCP server, such as bambot's, and calls its tools from the command line (bambot#476). It's built on bam.protocol's OAuth and MCP client (`submodules/bam.protocol/bam.protocol.client/README.md`).

```bash
bam mcp login --server=https://dev.bambot.net/mcp --scope="mcp:read mcp:write"
bam mcp tools
bam mcp call --tool=directory_list --args="path=notes;depth=2"
bam mcp call --tool=file_write --args='{"path":"a.cs","content":"int x;"}'
bam mcp logout
```

- `login` finds the server's authorization server (whoiam.is for bambot), registers `bam` as a client the first time, and opens your browser to sign in. If no browser opens, it prints the address to go to. The default scope is `mcp:read`. The server you sign in to becomes the default, so `--server` is optional on the other commands. If the authorization server has registered a client for `bam` ahead of time, pass it with `--clientId=<id>` and nothing is registered.
- `tools` lists each tool's name and description.
- `call` sends one tool call and prints its text. `--args` is `name=value` pairs separated by `;`, trimmed. A value that reads as JSON (`2`, `true`, `{"a":1}`) is sent as JSON, and anything else as a string. A value holding `;` or surrounding spaces can't be written that way: pass the whole arguments object as JSON instead (`--args='{"content":"int x;"}'`), which is sent exactly as written. A tool that needs approval on the server waits until it's approved there, or until the call's 5 minutes run out.
- `logout` forgets the server on this machine: its client id, key and sign-in. The grant at the authorization server stays until it expires or you disconnect `bam CLI` there, under Connected apps on your account page. `logout` names that server: the one this sign-in was made with, such as dev.whoiam.is for dev.bambot.net, which is a different site from whoiam.is.

What's kept between runs, per server, is under `~/.bam/mcp`: the client id, the DPoP key the tokens are bound to, the refresh token, and the issuer and exact server URL they belong to. The files aren't encrypted: on Unix only you can read them, and on Windows they rely on your profile folder's permissions. Anyone with a copy of the folder can act as you until the grant ends. Access tokens are never written down; each run refreshes.
- If the server's metadata names a different authorization server than the one you signed in with, `tools` and `call` send nothing and ask you to sign in again, and `login` registers afresh with that server.
- If the authorization server no longer knows `bam`'s client (whoiam.is forgets one unused for 30 days), the next command says so and forgets it, so `login` registers again. A `login` that reuses such a client fails, because the sign-in page never comes back; it forgets the client too, so running `login` again works. A `login` that fails for any other reason (Deny, a closed tab) keeps a sign-in that still works. A client given with `--clientId` is never forgotten or replaced: if the authorization server stops knowing it, `bam` says to get a new id or to `logout` and let `bam` register. A `login --clientId` is saved only once its sign-in succeeds. One `bam mcp` command at a time runs against a server, so two can't spend the same refresh token. Text from the server is printed with escape sequences and direction overrides removed, and a redirect from the server is refused rather than followed.

### Making a lane's desk signing key
Each session lane signs its requests to the owner desk (threeheadz-platform#16) with its own key: one per lane, machine and level (bamtk#557). The desk never registers a key over the internet. A session makes its key here, and release-ops adds the printed entry to that level's lanes file on the server.

```bash
bam desk key create --lane=client --level=dev
bam desk key show --lane=client --level=dev > client.dev.json
bam desk key show --level=dev --handle=client.vivobook.dev
```

- `--level` is `dev`, `test` or `production`, spelled out. Every command prints the level it's using, and each level's keys sit in their own folder, `~/.bam/desk/keys/<level>/`, so a dev key can never sign for production.
- The handle defaults to `<lane>.<machine>.<level>`, such as `client.vivobook.dev`. The machine name is lower-cased, and anything other than a letter, digit, `_` or `-` becomes `-`. Pass `--handle=<handle>` for another: 1 to 64 ASCII letters, digits, `.`, `_` or `-`, starting with a letter or digit. One lane can have keys on several machines, each under its own handle. The lanes file maps every handle to its lane.
- A lane is up to 32 lower-case letters, digits or `-`, starting with a letter.
- `create` refuses to replace a key the handle already has, and names its level and lane. `--replace` makes a new one. The old key pair and its entry are kept beside it with `.replaced-<UTC time>` added to their names, so a mistaken replace can be undone by renaming them back. From the moment you replace it, the lane signs with the new key, and the desk refuses it until that level's lanes file has the new entry. On production, changing that file is a release, so replace a production key only when you mean to.
- A `--handle` that ends in another level's name (`client.box.dev` at `--level=production`) is refused, so a handle never reads as the wrong level in a lanes file.
- `show` reads the public key and fingerprint from the saved key itself, so you can check them against a lanes file before adding an entry. Given `--lane`, it refuses a key made for another lane.
- When a command succeeds, the entry goes to stdout and everything else to stderr, so `show ... > file.json` captures just the entry. A command that fails still prints its message on stdout (bam.console#17), so redirect `show`, not `create`. A refused `create` with `> file.json` would replace the file with the error. Check the exit code in a script. The entry is one JSON object with only public values, fields in this order:

```json
{
  "lane": "client",
  "handle": "client.vivobook.dev",
  "level": "dev",
  "publicKey": "-----BEGIN PUBLIC KEY-----\n...\n-----END PUBLIC KEY-----\n",
  "fingerprint": "64 lower-case hex digits"
}
```

`publicKey` is the ECC key, the one bam.protocol's request proofs are signed with. `fingerprint` is `PublicKeyFingerprint.Of` of it: SHA-256 of its canonical DER SubjectPublicKeyInfo. The desk recomputes it and refuses an entry it doesn't match. The private halves never leave `~/.bam/desk/keys/<level>/`, and neither command prints or logs them. The files aren't encrypted: on Unix only you can read them, and on Windows they rely on your profile folder's permissions. Lanes on one machine run as the same user, so separate keys stop mistakes and let one lane be cut off, but don't stop a hostile session on that machine (see the design). Set `BAM_DESK_KEYS` to keep the keys somewhere else. On Windows the folder inherits its parent's permissions, so keep it under your profile, never in a shared folder.

The commands are named `key-create` and `key-show`. Typing them as two words works through bam.command's two-word commands (bam.command#19).

### Posting to the owner desk for a lane
A session posts and reads for its own lane on the owner desk (threeheadz-platform#16) with `bam desk` (bamtk#450). Every request, reads included, goes to the desk's lane API under `/desk/api`, signed with the lane's key from `bam desk key create` as a `BAM-REQUEST-PROOF-2` proof for the desk's origin (bam.protocol's `ActorAuthRequestDecorator`, which also gets the desk's server token from `/actor/token`). The desk takes the lane from the key, never from the request. Redirects are never followed.

> Provisional: the desk's routes (bam.sites#236) aren't deployed yet. These commands are built and tested against a stand-in that follows the agreed wire contract, and may change when the routes are on dev.

Every lane command takes the same options, and prints the level, lane, key and desk it uses on stderr:

```bash
--level=dev|test|production       # required; each level has its own keys, address and cursors
--lane=<lane> or --handle=<handle> # which key signs: the lane's default handle on this machine, or a named one
--host=<https origin>             # optional; otherwise ~/.bam/desk/levels/<level>/settings.json "host", otherwise
                                  # https://dev.assistant.threeheadz.com, https://test.assistant.threeheadz.com or https://assistant.threeheadz.com
```

| Command | Route | Who |
|---|---|---|
| `mine [--for=<lane>]` | `GET mine` | your lane; the assistant can name another |
| `status set`, `status remove` | `POST`/`DELETE status/{id}` | the owning lane, the assistant |
| `reminder set`, `reminder remove` | `POST`/`DELETE reminders/{id}` | the owning lane, the assistant |
| `guide set --file=<guide.json>`, `guide remove` | `POST`/`DELETE guides/{id}` | the owning lane, the assistant |
| `lane set` | `POST lane` | your lane, the assistant |
| `ask` | `POST questions/{id}` | the lane it's for, the assistant |
| `withdraw`, `result`, `picked-up` | `POST questions/{id}/withdraw`, `/result`, `/picked-up` | the lane it's for, the assistant |
| `answers` | `GET answers?epoch=&since=` | the lane it's for, lanes named beside it, the assistant |
| `watch` | `GET events` | events the lane may read; the assistant gets all |
| `inbox`, `inbox reply`, `inbox seen`, `inbox done` | `GET inbox`, `POST inbox/{id}/reply`, `/state` | the assistant |
| `summary set`, `summary remove` | `POST`/`DELETE summary/{id}` | the assistant |

There is no import command, and no command answers a question, adds a note from the owner, marks a reminder done or dismisses a summary.

```bash
bam desk status set --level=dev --lane=client --id=bam-desk --version=0 --section=progress --title="bam desk in review" --links="PR|https://github.com/BryanApellanes/bamtk/pulls"
bam desk ask --level=dev --lane=assistant --for=release-ops --id=dev-dns --version=0 --tier=P1 --text="Add dev's DNS?" --options="a=Yes*;b=Not yet" --blocks="the dev demo" --ref="Server1#508"
bam desk answers --level=dev --lane=client
bam desk watch --level=dev --lane=assistant
```

- **Versions.** Every write takes `--version`: 0 to create, else the version you last read. A remove sends it in the query (`DELETE status/{id}?version=N`) with no body, because proxies drop a DELETE's body; every other write sends `{version}` in its JSON body. `mine` lists the lane's status items, reminders, guides and questions, each with its id, version and title (a question shows its `text`, since questions have no title), and the lane's page (`board`) with its version and what it's doing. The desk answers `200 {version}` with the new version, the old one plus one, and the command prints it on stdout. That holds for every write: a remove returns the removed record's new version, and making a record again at that id continues from it (send that version, not 0); `withdraw`, `picked-up` and `result` return the question's new version. Anything else fails the command, with what to do next: `409 stale` (it changed, or the id is taken; the message names the desk's version), `409 closed` (the question is already answered, or the note's thread is full; ask again under a new id), `409 not_answered` (`picked-up` or `result` on a question the owner hasn't answered yet; it says "not answered yet"), `400 invalid` (the desk couldn't read the body), `403`, `404` (no record has that id) (the key isn't in that level's lanes file, or the clock is off), `413` (over the lane's size limit) and `429` (it says how long `Retry-After` asks you to wait). A `401` is first taken as a stale server token, since the desk's token key changes when the site restarts: the client gets a new token from `/actor/token` once and sends the request again, and only a second `401` fails.
- **Lists on one line.** `--links="text|https://...;text|https://..."` (https only), `--alsoFor=web,release-ops`, `--queue="a;b"`, `--points="a;b"`, and `--options="a=Approve*;b=Wait"` with `*` after the recommended label. A guide, and a question with long background, are written as JSON and passed with `--file`; the fields are the record's, camelCase (`title`, `why`, `when`, `note`, `steps` with `text`, `links` and `script`; or `tier`, `text`, `options`, `blocks`, `ref`, `context`, `guideId`, `allowsMany`, `alsoFor`, `links`, `script`, `isProductionApproval`).
- **For another lane.** The assistant posts for another lane with `--for=<lane>`. The desk checks it against the assistant's key; any other lane's key is refused.
- **`answers` and `inbox`** print each answer or note, its thread and images, and the full list of what it can't start without the owner's word in the session's own tab. Every answer also says it isn't a production go. `answers` then marks as picked up the answers to your own lane's questions, and only those. The assistant marks another lane's answer with `picked-up` after passing it on.
- **Cursors.** `answers`, `inbox` and `watch` each keep the desk's epoch and revision together, per level and key, in `~/.bam/desk/levels/<level>/`. When the desk's epoch changes (after a restore), the reply is everything from revision 0, and the command says so.
- **`watch`** prints each event as `<epoch>.<revision> <kind> <id>`, reads the new answers when one is answered, and, for the assistant, the new notes when the Inbox changes. With no place kept yet it reads first (`answers`, and `inbox` for the assistant) and opens the stream with `Last-Event-ID` set to the place that read gave, because the desk streams from now when asked with no place: a change made between the read and the stream opening is still taken. When the stream drops it connects again, backing off up to a minute (or as long as a `429` asks), and resumes with `Last-Event-ID`. An event from a new epoch is taken whatever its revision. The assistant's watch tells the desk it checked (`POST checked`, no body; any other lane's key is refused) on each connection. It stops on `401`, `403` or `404`, and on Ctrl+C.
- **Not used.** `GET images/{hash}` (the assistant's route for a note's image) isn't called: `inbox` prints each image's hash, type and size only.
- Desk text is printed with control characters, direction marks and zero-width characters removed.

### Saving and running a card's script
Some cards and guide steps ask the owner to run something. The page never carries the script to paste: a session saves it on the owner's PC, and the card copies one short command that always looks the same, `bam desk run <id>`.

```bash
# a session, on the owner's PC
bam desk script owner --mark                     # once, on the owner's PC
bam desk script save --file=restart.sh --id=restart-dev --level=dev --lane=release-ops --title="Restart dev's desk" --shell=bash --host=bryan@192.168.4.44 --admin
bam desk script save --file=step2.ps1 --guide=setup --step=2 --level=dev --lane=web --title="Install the passkey" --shell=pwsh --host=local

# the owner
bam desk run restart-dev
bam desk run                                     # lists the saved scripts
```

- `script save` keeps the exact bytes (up to 16 KiB) in `~/.bam/desk/scripts/<id>.script`, and beside them a record: the title, the lane, who saved it (user@machine), when, its SHA-256, the shell (`bash`, `sh`, `pwsh`, `powershell` or `cmd`), the host (`local`, or an ssh destination), whether it needs an administrator, and the level. None of that comes from the desk.
- A guide's scripted steps each get their own id: `--guide=setup --step=2` saves `setup-step-2`.
- It refuses on any machine other than the owner's PC, and says so: the owner's PC is the one `script owner --mark` named. It refuses to replace a saved script unless given `--replace`, and refuses the same id for another level even with `--replace`.
- `run` takes one id: 1 to 64 of A-Z, a-z, 0-9, `.`, `_` and `-`, not starting with `-`. It reads the saved bytes once and refuses if they're missing or don't match the record's SHA-256. Otherwise it shows the title, level, lane, who saved it and when, where and how it runs, whether it has run before, whether it replaced an earlier script, and the script, with every character that can't be shown written as `<U+XXXX>`. Then it waits for `y`. There's no option that skips the question.
- It runs exactly the bytes it checked. On the PC, they're written to a private file in your temporary folder, which is removed afterwards. As an administrator, it uses `sudo` on Linux and macOS, and on Windows starts the shell elevated through UAC in its own window. On another host, it runs the PC's own `ssh -t`: the bytes travel base64-encoded on the command line into a private temporary folder on that host, which is removed when the script ends, so the script keeps the terminal for its questions and `sudo`'s password. A copy kept on that host is never used. `cmd` scripts run only on the PC.
- It prints numbered steps and the exit code. A failed ssh connection (exit 255) is said as such. A script that ends with a non-zero code fails the command.

### Checking a catalog
`bam catalog check` reads a `catalog.json` the way a host does, with bam.catalog's `FileCatalogSource` and `CatalogRules` (`submodules/bam.catalog/README.md`), and says whether it's sound (bamtk#517, story 4 of threeheadz-tracker#94).

```bash
bam catalog check --file=catalog/catalog.json
```

- A sound catalog prints one line saying what it holds, for example `... is sound: 21 applications, 9 products, 7 SKUs, 3 bundles and 18 domains.`, and exits 0.
- A broken one prints `... has N problems:` and one `- subject: what's wrong` line per problem, then a one-line summary, and exits 1. That covers a missing file, a file that isn't JSON, an unknown or repeated key, and every rule finding: a duplicate handle, a link to an entry that doesn't exist, a reserved name, a bad value.
- `--file` can be relative to the current folder, and can be given as `--file <path>` too.
- Text from the file is printed with control characters and direction overrides removed, so a hostile file can't send terminal escapes.

### Defining a new console command
```csharp
using Bam.Console;
using Bam.DependencyInjection;
using Bam.Services;

[ConsoleMenu("mycommands")]
public class MyCommands : ConsoleMenuContainer
{
    public MyCommands(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    public override ServiceRegistry Configure(ServiceRegistry serviceRegistry) => serviceRegistry;

    [ConsoleCommand("greet")]
    public void Greet(string name)
    {
        Message.PrintLine("Hello, {0}!", name);
    }
}
```

### Registering a custom command broker
```csharp
ServiceRegistry registry = BamCommandContext.Current.ServiceRegistry;
registry
    .For<ICommandBroker>().Use<CompositeCommandBroker>();
```

## Known Gaps / Not Yet Implemented

- **`CompositeCommandRunner.Run`** -- The `Run` method throws `NotImplementedException`. It is declared but has no functional implementation, meaning composite command execution through this runner is not yet operational.
- The `code` demo menu was removed in bamtk#179 so the public tool lists only real commands. The dispatch tests use a fixture menu in `bam.tests` instead.
