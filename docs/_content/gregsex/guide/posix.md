---
title: POSIX BRE and ERE
description: Issue 7/2018 C-byte Basic and Extended Regular Expressions with leftmost-longest match selection and POSIX submatch precedence.
---

`PosixProfile` implements named **POSIX Issue 7/2018** Basic (`PosixDialect.Basic`) and Extended
(`PosixDialect.Extended`) regular expressions in the `C`/`POSIX` byte locale (`PosixBre2018-CByte` /
`PosixEre2018-CByte`).

## Leftmost-longest semantics

Unlike Perl/ECMAScript/.NET engines that return the first alternative to succeed, POSIX selects the **earliest, longest
whole match** and then maximizes submatches from left to right:

```csharp
using GregsEx;

var pattern = PosixFunctions.Parse("(a|aa)(a?)"u8, RegexProfiles.PosixExtended);
using var workspace = pattern.CreateWorkspace();
Span<PosixMatch> matches = stackalloc PosixMatch[3];

var status = PosixFunctions.RegExec(workspace, "aa"u8, matches);

if (status == RegexSearchStatus.Match)
{
    Console.WriteLine($"{matches[0].Start}, {matches[0].End}"); // 0, 2 ("aa")
    Console.WriteLine($"{matches[1].Start}, {matches[1].End}"); // 0, 2 ("aa")
    Console.WriteLine($"{matches[2].Start}, {matches[2].End}"); // 2, 2 ("", participated)
}
```

In ordered-alternation flavors such as ECMAScript, `(a|aa)(a?)` matches group 1 as `"a"` and group 2 as `"a"`. Try the
exact same pattern in the [playground](/gregsex/playground/) and switch between **POSIX ERE** and **ECMAScript 2025**
to compare the captures side by side.

## BRE vs ERE and flags

- **`PosixDialect.Basic` (BRE)**: groups use `\(` `\)`, intervals use `\{m,n\}`, and backreferences `\1`–`\9` are
  supported; bare `(`, `)`, `+`, `?`, `|` are literal characters.
- **`PosixDialect.Extended` (ERE)**: groups use `(` `)`, intervals use `{m,n}`, alternation `|` and quantifiers `+`/`?`
  are operators; standard ERE has no backreferences.
- **`PosixCompileFlags`**: `IgnoreCase` (`REG_ICASE`), `Newline` (`REG_NEWLINE`), `NoSub` (`REG_NOSUB`).
- **`PosixExecutionFlags`**: `NotBol` (`REG_NOTBOL`), `NotEol` (`REG_NOTEOL`).
- **`PosixFunctions.RegError`**: formats `PosixErrorCode` values into ASCII error strings.

:::note
POSIX profiles operate on uninterpreted bytes 1–255 in the `C`/`POSIX` locale with no NUL bytes. Arbitrary host
locales, GNU/BSD extensions, and Issue 8 changes are explicitly out of scope.
:::
