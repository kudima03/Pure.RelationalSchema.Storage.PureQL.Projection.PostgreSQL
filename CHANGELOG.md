# Changelog

All notable changes to `Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL` are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.1.0-preview.0.2.0] - 2026-11-29

### Changed

- `Pure.RelationalSchema.Storage.PureQL.Projection` 0.1.0-preview.7.1.0 and `Linq.Expressions.Translation.PostgreSql` 0.1.0-preview.0.11.0 (tested through `Pure.RelationalSchema.Storage.PostgreSQL.Querying` 0.1.0-preview.0.13.0).
- The order and the comparison of strings in a tree, `StringComparer.Ordinal` and `string.CompareOrdinal`, which the interpreter means by code point, are rewritten into `PostgreSqlCollation.C` (`COLLATE "C"`). Since 0.1.0-preview.0.10.1 the translator takes the two for the order of UTF-16 code units, where a character above U+FFFF comes before U+E000..U+FFFF.
- A table whose provider is the interpreter's own (a `PureQLProjection` read as a table) is the origin's table itself, as a table held in memory is: its provider runs a tree in .NET, where a BCL shape had .NET's meaning (`length` of `"😀x"` was 3) and a marker failed with `ArgumentException`.
- A filtered table under the dataset (`new PureQLPostgreSqlSchemaDataSet(new PureQLFilteredSchemaDataSet(...))`) is read from the origin's provider with its condition rewritten, so a query that runs in memory reads it also where the condition holds a rewritten function. A condition PostgreSQL cannot compute still fails that read (README, *Known gaps*).

### Fixed

- A function whose operands read no row (literals and parameters) is no longer rewritten: the translator computes it in .NET before it writes the statement, and computed the BCL shape with .NET's meaning: `length("a😀b")` was 4 for 3, `position("a😀b", "b")` 4 for 3, `position("abc", soft hyphen)` 1 for 0, `asString(-12)` under sv-SE `−12` (U+2212). The remainder of two such integers is the interpreter's `Modulo`, where `long.MinValue % -1` failed with `OverflowException`.
- The condition of a filtered table under the dataset is rewritten with the rest of the tree: a function in it stayed the interpreter's, and the provider refused a query it translates in the other order.
- A `digits` parameter of `round` or `truncate` bound to null leaves the call as it is, and the result is null in every row, where the rewriter failed with `InvalidOperationException`.
- A window whose frame, buckets or offset reads a row, and a recursion whose depth does, are left as they are, where the rewriter failed with `InvalidOperationException`; a parameter read after a lambda that declares it is no longer taken for closed.
- A recursive subquery with a `maxDepth` below 1 is not rewritten, so it fails as in memory, where PostgreSQL returned the seed.
- A table of the dataset captured in a lambda of LINQ composed over a table (`table.Where(row => table.Any())`) is the origin's in the tree, where the origin's provider refused it ("reads sources other than stored tables").

## [0.1.0-preview.0.1.0] - 2026-11-25

### Added

- `PureQLPostgreSqlSchemaDataSet`, a schema dataset over an `IStoredSchemaDataSet` whose tables rewrite the trees of a `PureQLProjection` (`Pure.RelationalSchema.Storage.PureQL.Projection` 0.1.0-preview.7.0.1) for the origin's provider, where PostgreSQL computes exactly what the PureQL specification defines: window functions (`rowNumber`, `rank`, `denseRank`, `percentRank`, `cumulativeDistribution`, `ntile`, `previous`, `next`, and `count`, `sum`, `min`, `max`, `any`, `all` over a window) over frames of rows and ranges of numbers, days, seconds and months as `PostgreSqlWindows.Over`, recursive subqueries as `PostgreSqlRecursion.WithRecursive` with the same `maxDepth`, and `length`, `position`, `replace`, `asString` of an `integer` or a `uuid`, `modulo`, `integerDivide`, `round` and `truncate` with literal or parameter digits, `quarter`, `dayOfWeek`, `microsecond` and `startOfYear` ... `startOfSecond` without a zone as the BCL shapes of `Linq.Expressions.Translation.PostgreSql` 0.1.0-preview.0.10.0. Everything else is left as it is, refused by the provider and run in memory. Through `Pure.RelationalSchema.Storage.PostgreSQL.Querying` 0.1.0-preview.0.12.0, 147 of the 386 samples of `PureQL.CSharp.Model.Samples` 0.1.0-preview.4.1.0 are refused instead of 187.
