# Fix chains apply code actions themselves

Starting with RoslynTesting 1.1.0, a fix chain applies code actions to the test's
documents and follows named spans through the changes. Roslyn's `CodeFixTest` only
compares a whole fixed source with an expected one, so it can't express which finding is
fixed, what is true after each fix, or that the program still behaves the same.
`CodeFixTest` still creates the project and checks the original source, and
`WithFixedCode` still uses it for a pinned result.
