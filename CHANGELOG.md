# Changelog

All notable changes to `Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL` are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.1.0-preview.2.0.2] - 2026-12-29

### Fixed

- A condition that may fail no longer fails the query for a row an earlier `where` leaves out, where it is the `predicate` of `count`, `any` or `all`, or the only condition of an inner join of a filtered subquery ([#54](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL/issues/54)).
- A condition that may fail and reads a subquery whose rows have the same columns as those it filters no longer throws an `ArgumentException`: `in(multiply(2, id), s.id)` after another condition, or a `full` join of two filtered subqueries without an equality of their columns.

## [0.1.0-preview.2.0.1] - 2026-12-29

### Fixed

- Joins of three or more tables by one `double precision` or `real` column share the order of its key again: PostgreSQL sorted the whole result of the first join before the second, as every reading of the cell held a subquery of its own ([#50](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL/issues/50)).

## [0.1.0-preview.2.0.0] - 2026-12-28

### Added

- Decimal arithmetic in PostgreSQL is the specification's: `add`, `subtract`, `multiply`, `divide`, `sum` and `average` of decimals are computed exactly and rounded once, half away from zero, to 28 digits at every operation, and one of magnitude 10^28 or more fails the statement, wherever a query reads it: in its columns, a filter, `having`, an order, a group key, a window or a subquery ([#19](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL/issues/19)). Nothing is rounded where a result cannot have more digits (integers, and integers with short constants).
- `power`, `sqrt`, `exp`, `ln`, `log10`, `log`, `sin`, `cos`, `tan`, `asin`, `acos`, `atan` and `atan2` run in PostgreSQL, correctly rounded to 28 digits; an operand outside the domain of a function fails the statement.
- `asString` of a `boolean`, a `date`, a `time`, a `datetime` and a `decimal`, and every reading of text (`asInteger`, `asDecimal`, `asBoolean`, `asDate`, `asTime`, `asDatetime`, `asUuid` and their `tryAs...`) run in PostgreSQL, with exactly the interpreter's result whatever the settings of the session. A text is cast only where it is the one spelling of its type's literal.
- `substring`, `position` with a start, `trim` / `trimStart` / `trimEnd` of removables that are literals or parameters, and `concatWith` run in PostgreSQL. A start below 1 or a negative length fails the statement, for the rows that compute it.
- `splitPart`, `repeat`, `padStart` and `padEnd` run in PostgreSQL, also with an index, a count, a length, a delimiter or a fill that a row computes (`SPLIT_PART`, `REPEAT`, `LPAD`, `RPAD`). An index of 0 or a negative count fails the statement, for the rows that compute it.
- `matchesRegex`, `extractRegex` and `replaceRegex` run in PostgreSQL. A pattern of the specification's dialect is written as one of PostgreSQL's, whose rule for which of several matches is found is another: `matchesRegex` runs there for every pattern PostgreSQL can be given, but for the repetitions in which the regular expressions of .NET miss matches (see `README.md`), `extractRegex` and `replaceRegex` for those of them whose match is, for every text, the longest or the shortest one, which is decided from the pattern, a literal or the value of a parameter, before the statement is written.
- `week`, `weekYear`, `dateDiffMonths` and `datetimeDiffMonths` without a zone, and `timeFromParts`, run in PostgreSQL: every date and time function without a time zone now does.
- Every date and time function of a time zone runs in PostgreSQL: the parts, `asDate`, `asTime`, `startOfYear` ... `startOfMinute`, `asDatetime`, `datetimeFromParts`, `datetimeAddMonths` and `datetimeDiffMonths`, in a zone that is a literal, a parameter or computed by a row. A local time that occurs twice or never is read as the specification reads it, the first instant at which the clocks show it or a later time, and a text that is no name of the specification fails the statement also where PostgreSQL knows it (`US/Eastern`, `europe/berlin`, `GMT`). The rules of a zone are those of the server's time zone database, which may be another release than the client's. `datetimeDiffMonths` over keys or aggregates of a group that read a zone themselves still runs in memory.
- `truncate`, `round` of an integer and `round` of a decimal half to even with `digits` computed by a row, and `truncate` and `round` of an integer with `digits` below the largest power of ten a value has (`-29` for a decimal, `-19` for `truncate` of an integer), run in PostgreSQL.
- `upper`, `lower` and `foldCase` run in PostgreSQL, with Unicode's full mappings and the final sigma, and so does `removeDiacritics`. PostgreSQL 19 maps the few characters Unicode 17.0 added or gave a mapping, which the interpreter, with Unicode 16.0, keeps (README, *Known gaps*).
- `variancePopulation`, `varianceSample`, `standardDeviationPopulation`, `standardDeviationSample`, `covariancePopulation`, `covarianceSample`, `correlation`, `regressionSlope`, `regressionIntercept` and `regressionRSquared` run in PostgreSQL, over a group, over all rows and over a window: exact sums and one quotient of them, or its root, rounded once to the specification's 28 digits.
- `median`, `percentileContinuous`, `percentileDiscrete` and `mode` run in PostgreSQL, of every type, over a group, over all rows and over a window, with exactly the specification's result: the values are sorted and read by position, not by `PERCENTILE_CONT` (of double precision) or `MODE()` (whose choice among several is not the least).
- `average` of a constant runs in PostgreSQL.
- `average` over a window runs in PostgreSQL, also of dates, datetimes and times: the sum and the count of the window, divided exactly and rounded once to 28 digits.
- `min` and `max` of uuids over a window run in PostgreSQL.
- `first` and `last` over a window run in PostgreSQL: in any order over the whole partition, and over a frame in the order of the window, its first keys or the reverse of them.
- `"all"` in a range towards smaller keys over a date or a datetime that may be null, and a range in days on one side and in months on the other, run in PostgreSQL.
- `percentRank` and `cumulativeDistribution` over an order of constants run in PostgreSQL.
- A window function read lazily (under `if`, `coalesce`, `and` or `or`) whose operands may fail runs in PostgreSQL: they are computed only for the rows in the frame of a row that reaches the function. `any` and `all` of such a predicate still run in memory.
- `first` and `last` over a window with a predicate, or over a frame in any order, `min` and `max` of strings and `countDistinct` over a window, and `concatAll` over a window, in any order over the whole partition and in the order of the window over a frame, run in PostgreSQL.
- `previous` and `next` of a null datetime with a default run in PostgreSQL.
- A recursive subquery whose step groups by keys it all selects runs in PostgreSQL.
- An aggregate under a condition that reads an aggregate runs in PostgreSQL where the arithmetic in its selector cannot be out of range: a product with 0.1 or less, or one of at most 28 digits.
- Of the 386 samples of `PureQL.CSharp.Model.Samples` 0.1.0-preview.5.0.0, stored in PostgreSQL, 11 are still refused and run in memory, where 148 were. Every other one gives the text of every cell the interpreter gives in memory.

### Changed

- **Breaking:** PostgreSQL 18 is the oldest server supported; no version was stated before. The server is not asked for its version: on an older one a query whose statement uses what a later version introduced fails, it does not run in memory.
- Takes `Linq.Expressions.Translation.PostgreSql` 0.1.0-preview.0.12.0, whose `PostgreSqlNumeric` rounds a decimal once in the statement.
- A result of 10^28 or more fails the statement with the SQLSTATE 22P02 and a message that names the operation.
- A tree is rewritten once also by a dataset of a dataset.

### Fixed

- `average` with a predicate no longer fails for a row whose selector fails and whose predicate is null, which the aggregate does not read.
- A window read lazily whose `partitionBy` or `orderBy` may fail fails the query only where a row reaches the function, as the specification has it.
- A query of more than about ten window functions that sorts by a string and rounds what they compute runs in PostgreSQL.
- A selected quotient is rounded once: `divide(17, 11)` was 1.545454545454545454545454546 for 1.545454545454545454545454545. Three samples whose decimals differed in the last digit after arithmetic over several quotients are exact.
- Arithmetic over long decimals is read: `add(0.0000000000000000000000000001, 10)`, `multiply(0.0000000000000000000000000001, 0.1)` and a `sum` of long decimals failed with an `OverflowException`.
- A filter, `having` and an order compare the rounded result of decimal arithmetic: `multiply(0.0000000000000000000000000001, 0.1)` was above 0, `divide(4, 3)` was not `1.333333333333333333333333333`, and `multiply(9999999999999999999999999999, 2)` did not fail (#19).
- A `double precision` or `real` cell of more than 28 decimal places is rounded as the interpreter reads it, also where a query computes with it or compares it.
- A `double precision` cell of 2^54 or more, or a `real` one of 2^25 or more, is read as the interpreter reads it: 37653685401963860 was 37653685401963856, and -4262035726225952000 was -4262035726225951700, as the shortest text of a double is another one in PostgreSQL where the one of .NET is half way between two doubles. A cell no decimal holds (2^96 or more) fails the statement also where it is only compared.
- A date or a datetime moved outside the years 0001 to 9999 (`dateAddDays`, `dateAddMonths`, `datetimeAddSeconds` and the others) fails the statement wherever the query reads it, as in memory: compared, sorted, grouped, joined, ranked, partitioned, listed by `distinctBy`, looked up by `in`, aggregated, or moved back. It failed only where the statement returned it.
- A value that may fail (a division by zero, an integer out of range, a text that is no literal) no longer fails the query for a row a condition before it, a join or a page leaves out, where PostgreSQL evaluated it first: `and(lessThan(id, 5), greaterThan(integerDivide(10, n), 1))` under a costlier first condition, a condition beside the key of a join, the key of a second join, or a selected `integerDivide(10, n)` under `take: 3`.
- `round` of a decimal to `digits` from -28 to -23 that a row computes or a parameter gives scales by the exact power of ten, where it was scaled by that of a double: `round(2469135780246913578024691.34, -24)` was 1999999999999999966445568 for 2000000000000000000000000.
- `round` of a decimal to `digits` a row computes is read where the value has many digits before the point: `round(12345678901234.56789012345678, 10)` failed with an `OverflowException`.
- A query of more than about ten window functions runs in PostgreSQL, also under a filter over them and with statistics: the columns of its rows were named by paths that share the 63 characters PostgreSQL keeps of a name, and the query ran in memory.
- A window function that may fail, read under a check of its own value for null, runs in PostgreSQL: every row evaluates it in the check.
- `round` and `truncate` whose `digits` read no row and fail (`modulo(1, 0)`, `asInteger("x")`) are an error only where a row evaluates them: the query failed also where none does.
- `round` and `truncate` of a decimal to literal or parameter `digits` above 0 are read where the value has many digits before the point: `round(12345678901234.56789012345678, 16)` failed with an `OverflowException` or an `IndexOutOfRangeException`, as the places PostgreSQL fills with zeros are more digits than a decimal is read with.
- `round` of a decimal to literal or parameter `digits` below 0 fails where the result reaches 10^28, as the specification does: `round(9999999999999999999999999999, -1)`, compared in a filter, was 10^28.
- Arithmetic over `percentRank` and `cumulativeDistribution` (`add(100, percentRank())`) is read, and `asString` of one runs in PostgreSQL: they failed with an `OverflowException` and a `FormatException`.

## [0.1.0-preview.1.0.0] - 2026-12-21

### Changed

- **Breaking:** `Equals` of `PureQLPostgreSqlSchemaDataSet` throws `NotSupportedException` for every argument, also for the dataset itself, `null` and another type, and so do `GetHashCode` and `ToString`, which threw it already through the origin. Two datasets of one origin were equal, and `Equals` of datasets of different origins threw once the origin's `Equals` threw (`Pure.Collections.Generic` 0.1.0-preview.4.0.0). This also affects `==` and `!=` between two different instances and `x == null` on a non-null variable: use `x is null`.
- Takes `Pure.RelationalSchema.Storage.PureQL.Projection` 0.1.0-preview.8.0.0, `Linq.Expressions.Translation.PostgreSql` 0.1.0-preview.0.11.4, `Pure.Collections.Generic` 0.1.0-preview.4.0.0 and `Pure.RelationalSchema.HashCodes` 4.0.0 (tested through `Pure.RelationalSchema.Storage.PostgreSQL.Querying` 0.1.0-preview.1.0.0). The interpreter now compares a decimal range bound exactly, as PostgreSQL does, so a window whose `range` is a decimal distance has one result translated and in memory ([interpreter #293](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection/issues/293)).

### Fixed

- Aggregates over different tables, projections or filtered datasets are told apart without their `Equals`, which throws with the new dependencies: a query with an aggregate that may fail under a condition, next to an aggregate over another table, ran in memory instead of in PostgreSQL (with the same result).

## [0.1.0-preview.0.2.2] - 2026-12-17

### Fixed

- An aggregate of a group read lazily (in a branch of `if`, in an operand of `coalesce`, `and` or `or` after the first) whose selector or predicate may fail is computed over the rows of the groups that read it (the condition on the group's key as its `FILTER`), and left in memory where the condition reads an aggregate or the aggregate is over all rows: PostgreSQL computes every aggregate of every group, and `if(equal(coalesce(n, 0), 0), 0, sum(coalesce(integerDivide(10, n), 0)))` failed with a division by zero in the group of `n = 0` ([#20](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL/issues/20)).
- `first` and `last` of a selector that may fail compute it once, from `first` and `last` of each value it reads, where PostgreSQL computed it for every row of the group: `last(multiply(big, id), orderBy id)` failed with `bigint out of range` when only a row not taken overflowed (#20).

### Changed

- Takes `Pure.RelationalSchema.Storage.PureQL.Projection` 0.1.0-preview.7.1.3 and `Linq.Expressions.Translation.PostgreSql` 0.1.0-preview.0.11.3 (tested through `Pure.RelationalSchema.Storage.PostgreSQL.Querying` 0.1.0-preview.0.13.4). Nested string operators no longer double the SQL with every level, a datetime column is compared as the column itself, so that an index serves it, and statements PostgreSQL rejected are fixed; see the changelogs of the three.

## [0.1.0-preview.0.2.1] - 2026-12-11

### Fixed

- `"all"` in a range over an integer sort key is written as a distance no two integers are apart by (the largest decimal, for which the translator orders the key as a numeric), where the distance 9223372036854775807 left out the rows further away: under `range: {preceding: "all"}` a row whose key is 5 did not count one whose key is -9223372036854775808 ([#13](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL/issues/13)).
- `startOfYear`, `startOfQuarter`, `startOfMonth`, `startOfHour`, `startOfMinute` and `startOfSecond` of a datetime build a datetime of the kind `Utc`, so a query that holds one beside another datetime in one value (`coalesce`, `greatest`, `least`, a column of a set operation) runs in PostgreSQL, where the translator refused a value of two kinds and the query ran in memory.
- A table of the dataset a lambda reads otherwise than as a captured local (a property or a field of a captured object, a static, an indexer such as `dataset[table]`, a method or a delegate that returns it) is the origin's in the tree, where the origin's provider refused it ("reads sources other than stored tables").
- The condition of a filtered table under the dataset is rewritten also where a lambda captures the table by its own type (`table.Count(row => table.Any())`), where a function in it stayed the interpreter's and the provider refused the query.
- A window function read lazily (in a branch of `if`, in an operand of `coalesce`, `and` or `or` after the first) that aggregates, or takes `previous` or `next` of, what may fail is left in memory: PostgreSQL computes a window function for every row, and a division by zero in a partition whose rows do not evaluate the window failed the statement, where the specification raises no error.
- A hand-written `PureQLWindows.Over` whose lambdas are not written in place (a constant, a captured variable, a captured delegate as a sort key) is left as it is, where the rewriter failed with `InvalidCastException`.
- Two `PureQLPostgreSqlSchemaDataSet` of one origin are equal, where each compared the dictionary of tables it builds for itself.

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
