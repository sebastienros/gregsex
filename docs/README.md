# GregsEx documentation site

The documentation published at https://sebastienros.github.io/gregsex/, built by
[Douze](https://sebastienros.github.io/douze/) from this folder. The interactive playground at
`/gregsex/playground/` is the `playground/GregsEx.Playground` Blazor WebAssembly application.

The repository's design specifications, research notes, release notes, and benchmark manifests live alongside the site
in `specs/`, `research/`, `release/`, and `benchmarks/`; Douze builds only `_content/`, `_data/`, and `_includes/`.

## Build and preview

Install Douze:

```sh
curl -fsSL https://raw.githubusercontent.com/sebastienros/douze/main/install.sh | sh -s -- --preview
```

From the repository root:

```sh
douze serve -s docs                                  # http://localhost:8080/gregsex/
douze -s docs                                        # writes docs/_site; the site is docs/_site/gregsex
dotnet test --project playground/GregsEx.Playground.Tests -c Release
dotnet run --project playground/GregsEx.Playground   # playground on its own dev server
```

`.github/workflows/docs.yml` builds the site with Douze, tests and publishes the Blazor WebAssembly playground into
`docs/_site/gregsex/playground/`, and deploys `docs/_site/gregsex` to GitHub Pages.

## Layout

| Path | Content |
| --- | --- |
| `douze.yml` | Douze build workflow: front matter, Markdown, headings, syntax highlighting, layouts, link checks, and Pagefind search |
| `_content/gregsex/` | Pages served under `/gregsex/` matching GitHub Pages |
| `_content/gregsex/guide/` | User guide pages in Markdown |
| `_content/gregsex/assets/` | Site stylesheet, script, and logo |
| `_content/gregsex/playground/` | Placeholder replaced by the published Blazor WebAssembly playground |
| `_data/sidebar.yml` | Header and sidebar navigation |
| `_includes/` | Base and documentation layouts |
