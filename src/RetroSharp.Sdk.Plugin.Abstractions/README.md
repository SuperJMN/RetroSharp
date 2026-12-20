# RetroSharp SDK plugin authoring contract

This `net10.0` package is the **experimental** compile-time contract for authors
of RetroSharp SDK plugins. Add an exact `PackageReference` to build a plugin;
game authors only need `RetroSharp.Tool` and the SDK product package.

A plugin reads the program through program analyzers, which receive the bound
program as a semantic view (declarations, types, flow, writes and calls, each
with its span), report errors and warnings at its elements, read the resources
it declares, declare ROM tables, track static/global storage roots for
post-link layout resolution, and register post-link sidecars (`<rom-file-name><suffix>`)
that receive the linked target id, ROM file name, target RAM regions, raw RAM
symbols, and structured `Resolve` layouts. The program's text and
tokens never reach a plugin. It adds source as its package, its asset
importers' generated source and its analyzers' generated documents, which
implement the `[extension]` points of its library's source.

The NuGet package uses the shared RetroSharp release version. Its ABI contract
version is `0.5.0-preview.1` and the PE assembly version is `0.5.0.0`.
A plugin must declare the exact contract version and compiler ABI
`sdk-plugin-static-v2` in `retrosharp-package.json`. A contract change may
require recompiling plugins, even if the compiler's own version has not changed.
The compiler supplies this assembly at run time; do not put a private copy in
an SDK product's `plugin/` folder. See `docs/SdkAuthoring.md` and
`docs/adr/0003-sdk-plugin-abi-compatibility-policy.md` in the repository.
