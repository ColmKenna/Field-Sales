## Semantic Code Navigation (Zero-Grep Policy)
- **NEVER** use `grep`, `ripgrep`, or text search to find references to C# types, methods, properties, or enums (e.g., `OrderApiResult`).
- **ALWAYS** use the connected MCP/LSP semantic tools (`find_usages`, `findReferences`, `find_implementations`, `go_to_definition`, `get_symbol_info`).
- **Targeted Line Reads Only:** After `find_usages` returns file paths and line numbers, DO NOT read the entire file. Use line-range parameters (`offset` and `limit` of +/- 25 lines around the match) or `get_symbol_source` to inspect only the calling method.
- **Diagnostics over Builds:** After editing a file, call `get_file_errors` / `get_diagnostics` to check it for compile errors instead of running a full build.
- **Text search is fine for non-symbol lookups:** semantic tools only understand C# symbols. For anything else, grep/ripgrep (or the Grep tool) is the right tool: Razor page routes and `.cshtml`/`.razor` markup, JS/`.mjs` modules, JSON/config keys, SQL, XAML, string literals, and docs (`.md`). If a symbol lookup returns nothing for a name that exists in Razor markup, fall back to text search for that name.
