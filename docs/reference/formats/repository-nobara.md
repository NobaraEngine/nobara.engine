# The `repository.nobara` file

This page is the reference for `repository.nobara`, the file at the root of a
[module repository](../../explanation/glossary.md#module-repository): a
repository that holds modules, and neither the engine nor a game. It names
the clone of the engine that the modules build against, and the clones of the
other module repositories they use.
[`nobara generate`](../cli.md#in-a-module-repository) reads it.

## Example

```xml
<NobaraRepository format="1">
  <Name>Example Kit</Name>
  <Engine path="../nobara" />
  <Repository path="../example-ui" />
</NobaraRepository>
```

## Root element

`<NobaraRepository>` is the root element. Its required `format` attribute
holds the version of the file format; the current format is `1`. Every element
and attribute must be one of those listed on this page.

## Elements

| Element | Required | Content |
| --- | --- | --- |
| `<Name>` | Yes | Name of the repository, which names its solution and its folder in the solution of a game: letters, digits, spaces, dots, dashes, and underscores. It starts with a letter or a digit, and does not end with a dot. |
| `<Engine path="…"/>` | Yes | Root folder of a clone of the engine, relative to the file. |
| `<Repository path="…"/>` | No | Root folder of a clone of another module repository, relative to the file. Repeat it for each one. |

The file names clones, not modules: every module of a clone, a project
`src/<folder>/<name>/<name>.csproj` with a `module.nobara`, can be a
dependency of the modules of the repository. The repositories that a named
repository names count too, so naming a repository is enough to use it.

## Rules

- Every module repository names the same clone of the engine.
- A module comes from one clone only.
- Every dependency of the modules of the repository, optional ones included,
  is in one of the clones.
- `project.nobara` marks a game: a folder that holds both files is a game.

## SDK feed

The clones provide modules, not the SDK that builds them. The `NuGet.config`
of a module repository adds the feed of the clone of the engine, which [packing
the SDK](../../../tools/Nobara.Sdk/README.md#using-the-sdk) fills:

```xml
<configuration>
  <packageSources>
    <add key="nobara-local" value="../nobara/artifacts/packages" />
  </packageSources>
</configuration>
```

## Known limitations

- A dependency on a module published as a NuGet package is refused: every
  module comes from a clone.
- The file does not record which commit of a clone the modules build against.
