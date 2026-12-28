# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

All `dotnet` commands must be run from the `./src` directory.

```bash
dotnet restore
dotnet build --no-restore -warnaserror
dotnet format --verify-no-changes             # check code style (CI enforces this)
dotnet tool restore && dotnet csharpier check .   # CI enforces this too
dotnet test --no-build --verbosity normal      # unit and integration tests (Docker for Testcontainers)
dotnet pack --configuration Release -p:Version=<version> --output .
```

CI additionally passes `-p:AssemblyVersion` (pinned to the major) and `-p:FileVersion`; see `.github/workflows/publish-nuget.yml`. The mutation step is commented out in `build-and-test.yml` (Stryker over the Docker tests is slow); run `dotnet stryker` locally.

## Architecture

The adapter between the PureQL interpreter (`Pure.RelationalSchema.Storage.PureQL.Projection`) and PostgreSQL: the only package where PureQL meets PostgreSQL. The provider (`Pure.RelationalSchema.Storage.PostgreSQL.Querying`) and the translator (`Linq.Expressions.Translation.PostgreSql`) know nothing of PureQL; the interpreter knows nothing of PostgreSQL.

- **`PureQLPostgreSqlSchemaDataSet`** — the one public type: a `sealed record` implementing `IStoredSchemaDataSet` over an origin, with no equality (`Equals`, `GetHashCode` and `ToString` throw `NotSupportedException`, as those of the origin do), whose tables are a lazy hash-keyed dictionary (`Pure.Collections.Generic`, `TableHash`) of `RewritingTable.Of(origin's table)`: the origin's table itself when its provider runs a tree in .NET (`EnumerableQuery`, or a provider of the interpreter's assembly: a projection read as a table), otherwise a `RewritingTable`.
- **`RewritingTable`** — an `IStoredTableDataSet` whose `Expression` is `Constant(this, IQueryable<IRow>)` and whose `Provider` is a `RewritingProvider` over the origin's provider; enumeration (also asynchronous) is the origin's, and for an origin whose expression is a query (a `FilteredTable`) the origin's provider running that expression rewritten. The interpreter's `Execution` picks the provider of the first stored-table constant that is not `EnumerableQuery`, so a projection's tree reaches the `RewritingProvider`; its in-memory fallback (`LocalProvider`) enumerates the tables, i.e. the origins. A filtered origin whose condition the provider refuses fails that fallback: only the interpreter runs a tree in memory with its semantics, and it roots a scan on the stored table only for its own `FilteredTable` (README, *Known gaps*).
- **`RewritingProvider`** — every `CreateQuery` / `Execute` hands `Statistics.Rewritten(Aggregates.Evaluated(Rewriter.Rewritten(tree)))` to the origin's provider; a `NotSupportedException` from it makes the projection run its own (unrewritten) tree in memory.
- **`Rewriter`** — bottom-up `ExpressionVisitor`: a `RewritingTable` constant, or one a lambda reads (a closure field, or any other capture the origin's provider would evaluate: a member, a static, an indexer or a method call, a delegate, a conversion of one, closed and of a type a table has; `Held`, never while another capture is being evaluated), becomes `origin.Expression`, visited in its turn (so a `FilteredTable` origin keeps its `Where`, rewritten, converted where the lambda holds the table by its own type); `StringComparer.Ordinal` constants and `string.CompareOrdinal` become `PostgreSqlCollation.C` (the interpreter means code points, the translator UTF-16 code units); a `long % long` the translator may fold gets the interpreter's `Modulo` as its method; a call is offered to `Windows`, `Recursion`, then `Functions`; null means "leave it as it is".
- **`Windows`** — `PureQLWindows.Over(rows, partitionBy, orderBy, peers, frame, window => (window.Row, value))` → `PostgreSqlWindows.Over(rows, row => (object)partition, orderBy, frame constant, (row, window) => (row, value))`. The empty partition tuple is `null`, `partition => partition` (no order) is `null`. Declined (kept) when a lambda argument is not written in place (a constant, a captured variable, a captured delegate as a sort key), `ColumnNames` finds two derived-column paths sharing 63 characters, the frame has no PostgreSQL form, or `WindowFunctions` keeps the selector.
- **`WindowFunctions`** — rewrites the selector: `Row`, `Rows`, `RowNumber`, `Rank`, `DenseRank`, `Ntile` (int buckets, clamped to `int.MaxValue`), `Has(shift) ? f(At(shift)) : default(Row)` → `Lag` / `Lead`; `PercentRank` / `CumulativeDistribution` only over the whole partition, as an exact ratio (`Ratio`: floor((2·p·10^28 + q)/(2q)) via numeric `%`, `TRUNC`, × 10^-28). Keeps `Enumerable.Average` and any other read of the window, and a read in a part not every row evaluates (a branch of a conditional, the right of `&&`, `||`, `??`) whose lambdas, or `previous` / `next` operand, may fail (`Fallible`): PostgreSQL computes a window function for every row.
- **`Fallible`** — whether an expression may fail for some row: anything but reads (of a tuple, a window, a stored cell), constants, comparisons, conditions, tuples, value-keeping conversions and LINQ's operators.
- **`Aggregates`** — after the rewriting, an aggregate over a group's rows (rooted at an `IGrouping` parameter) or a subquery (`Queryable`) whose lambdas may fail, read in a part of a lambda not every group or row evaluates (conditions collected as for windows; the checks of a lifted operation, `x == null || y == null ? null : ...`, are not conditions of each other) and not computed where every one does (`Eager`, compared with `Same`): over a group with conditions that read no query and cannot fail, `group.Where(row => conditions)` (`FILTER`); otherwise `Kept(aggregate)`, a marker no provider knows. `rows.OrderBy(...).Select(f).FirstOrDefault()` with `f` that may fail → `f` over `FirstOrDefault` of each largest part that reads the row and cannot fail, under `rows.Any()` unless the rows are a group's (kept if `f` reads a query). A `Contains` (a subquery an operand is in) runs once before the query in the specification and is left. Not covered: a grouped query's aggregates computed for groups `having` removes (README, *Known gaps*).
- **`Statistics`** — last, the variances, covariances and regressions of `PureQLAggregates` as one quotient of exact sums. `Moments` holds the sums (n, x, xx, y, yy, yx, each `Sum(value => present ? term : 0)`: never a `Where`, which the translator would test before the filters the rows have) and the formula of each statistic; `Ratio` divides exactly and rounds once (its header comment is the proof: a plain division is rounded by the translator and again by the interpreter); `Named` splits the projection of groups (with their having and order) or of a window into a derived table of what it reads and the lambdas over its columns, so that each sum is written once; over all rows the sums are one group's (`GroupBy(value => 1)`). `Quotients` finds the values computed with a decimal division or `Average`, whose statistics are kept.
- **`Same`** — structural equality of two trees, lambda parameters mapped by position; an unknown node is never the same. A constant is the same as an equal one only where its equality is its value (a string, an enum, a non-generic value type of the BCL); any other only as itself, since its `Equals` may throw (a dataset, a projection, a stored table).
- **`Frames`** — `PureQLFrame` → `PostgreSqlFrame` (see its header comment for every rule: whole partition, rows, ranges, "all" over nullable keys (the largest decimal for a number, also an integer), the 4714 BC limit of PostgreSQL's timestamps, which side subtracts when descending).
- **`Recursion`** — `PureQLRecursion.Recursive` (IQueryable form) → `PostgreSqlRecursion.WithRecursive(seed, next, maxDepth)` with `maxDepth` computed (`Closed`); kept when the depth is no value or below 1.
- **`Functions`** — a table from interpreter method (type, name, parameter types) to a rule in `Text`, `Numbers` or `Temporal`, each returning the BCL shape or null (a datetime `Temporal` builds is of the kind `Utc`, as the translator refuses one value of two kinds). A call whose arguments are all `Closed.IsFolded` is never rewritten: the translator computes it in .NET, with the interpreter's function. The header comment lists what is rewritten and what is deliberately left, and why.
- **`Closed`** — computes the closed arguments the markers take as values (frames, offsets, buckets, depth, digits), which the interpreter writes as constants or bound parameter values; `TryValue` is false for what reads a row or has no value (a null parameter's `.Value`), which keeps the call. `IsFolded` says whether the translator's evaluator may compute an expression in .NET (no parameter, lambda or query operator in it).

**Exactness rule:** rewrite only where PostgreSQL then computes exactly the specification's result (its README, *Semantics*). A shape is chosen for the SQL the translator writes for it, not for its .NET meaning, so nothing the translator folds in .NET (a part of a tree that reads no row) may be a shape. Every deliberate non-rewrite has a comment and a test that it still runs in memory with the right result.

**Not AOT-compatible** (`IsAotCompatible = false`), like the interpreter. **Target framework:** net11.0 only. **Package validation:** `EnablePackageValidation = true`, with `PackageValidationBaselineVersion` currently `0.1.0-preview.1.0.0`, the latest release. Breaking API changes against the baseline fail the build.

**Tests** (`src/Tests/...Tests`):
- `Rewriting/` (no Docker): `FramesTests` (every frame form → SQL text or kept), `WindowTests`, `HandWrittenWindowEdgeTests` (lambdas not written in place), `CapturedTableEdgeTests` (tables a lambda reads through a capture), `RecursionTests`, `FunctionTests` (tree in → `Data/TreeText` out, and kept trees unchanged), `ClosedTests`, `ClosedOperandTests` (functions, remainders and string order of what reads no row), `AggregateTests` (aggregates guarded, kept or taken from the values of one row, and `Same`), `StatisticTests` (statistics as quotients of sums, where the sums are, and kept ones), `SampleTreeTests` (every sample's rewritten tree over `Data/RefusingTable`s: no `RewritingTable` left, one marker or PureQL operator per window and recursion, and the in-memory result unchanged).
- `DataSet/` (no Docker): the dataset is its origin (`Data/RefusingTable`, `Data/PassingTable`).
- `Samples/TranslatedSampleTests` and `Semantics/` (Docker, `Data/PostgreSqlDatabase`: the `Pure.RelationalSchema.Storage.Samples` fixtures and `Data/Readings` stored in PostgreSQL by raw SQL, as the interpreter's tests do). Every sample through the dataset gives its expected result and exactly (`Data/ResultText`, cell text) the interpreter's in-memory result; `Refused` lists the samples still run in memory (it fails when one starts being translated: remove it), `DividedInPostgreSql` the translated samples whose decimals still differ in the last digit after arithmetic over several quotients, `ReadingNoStoredTable` those with no stored table. `Semantics/*TranslationTests` run JSON queries (`Data/Json`, `PureQL.CSharp.Model.Serialization`) over `t.readings` and compare translated with in-memory results (`Data/Translation`); `RatioTranslationTests` runs `Ratio` over `VALUES` at the bounds of the rounding against big-integer arithmetic.

## Code Style

Enforced by `.editorconfig`, `dotnet format --verify-no-changes` and csharpier in CI:

- No `var` — always use explicit types
- No expression-bodied methods, constructors, or operators; expression-bodied properties and accessors are required
- Private fields: `_camelCase` (underscore prefix)
- File-scoped namespaces, `using` directives outside the namespace
- Allman brace style
- Max line length: 90 characters
- Pattern matching preferred over `is`-with-cast and `as`-with-null-check
- A chained constructor with an empty body is written as a body that assigns, since csharpier and `dotnet format` disagree on `) { }`; `Data/TreeText.cs` is in `.csharpierignore` for the same reason

## Commit Messages

Do not mention Claude or AI assistance in commit messages.
