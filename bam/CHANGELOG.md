# bam-toolkit changelog

Each release of the `bam-toolkit` package has a section here, headed `## <version>`. `nuget-publish.yml` refuses to publish a `bam-toolkit-v<version>` tag that has no section (bamtk#274).

## 2.0.0

The first release on nuget.org.

- `bam generate service-client` and `bam generate decorator`, each with an `-init` command that writes a starter config.
- `bam mcp login`, `tools`, `call` and `logout`: sign in to an MCP server and call its tools.
- `bam catalog check`: say whether a catalog file is sound and list its problems.
- `bam --help`, `bam help` and `bam <command> --help` list the commands bam can run; an unknown command exits 1.
- `bam --version` prints the version, the copyright line and the no-warranty notice; `bam license` prints the shipped LICENSE and `bam license --third-party` the shipped third-party notices; `--path` prints the file's path.
- Tools in the toolkit directory (`.bam/tools`) run as `bam <tool>`.
- `THIRD-PARTY-NOTICES.txt` at the package root carries the license and notice texts of the bundled third-party packages.
