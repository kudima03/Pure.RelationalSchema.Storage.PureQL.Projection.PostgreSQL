# Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL

Runs more PureQL queries as one PostgreSQL statement: a schema dataset that rewrites the trees of [`Pure.RelationalSchema.Storage.PureQL.Projection`](https://www.nuget.org/packages/Pure.RelationalSchema.Storage.PureQL.Projection) into the PostgreSQL markers and BCL shapes of [`Linq.Expressions.Translation.PostgreSql`](https://www.nuget.org/packages/Linq.Expressions.Translation.PostgreSql), wherever PostgreSQL then computes exactly what the [PureQL specification](https://github.com/kudima03/PureQL-Specification) defines.

[![.NET build & test](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL/actions/workflows/build-and-test.yml/badge.svg?branch=main)](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL/actions/workflows/build-and-test.yml)
[![Build and Deploy](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL/actions/workflows/publish-nuget.yml/badge.svg?branch=main)](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL/actions/workflows/publish-nuget.yml)
[![NuGet](https://img.shields.io/nuget/v/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL)](https://www.nuget.org/packages/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

## Overview

The interpreter compiles a PureQL query to one LINQ expression tree and hands it to the provider of its stored tables; [`Pure.RelationalSchema.Storage.PostgreSQL.Querying`](https://www.nuget.org/packages/Pure.RelationalSchema.Storage.PostgreSQL.Querying) translates it to SQL, or refuses it with `NotSupportedException`, and the interpreter then runs it in memory. The tree holds the interpreter's own operators and functions (`PureQLWindows`, `PureQLRecursion`, `PureQLText`, `PureQLMath`, `PureQLTime`, `PureQLConversions`, ...), which the provider does not know, as the provider and the translator know nothing of PureQL. This package is the one place where the two meet.

```csharp
IStoredSchemaDataSet stored = new PostgreSqlStoredSchemaDataSet(schema, connection);

PureQLProjection projection = new([new PureQLPostgreSqlSchemaDataSet(stored)], query);
```

`PureQLPostgreSqlSchemaDataSet` is its origin in every respect but one: each of its tables has a provider that rewrites the tree it is given and hands it to the origin's provider. Its schema, tables, rows and asynchronous rows are the origin's, LINQ composed over a table runs on the origin's provider (also where a lambda reads the table: a captured local, a member of a captured object, a static, an indexer or a method that returns it), and a table whose provider runs a tree in .NET, one held in memory (LINQ to Objects) or read from a `PureQLProjection`, is the origin's table itself. A query the origin's provider refuses still runs in memory, from the interpreter's own tree, so the result is the same with or without this package; only more of it runs in PostgreSQL. A dataset has no equality and no text: `Equals`, `GetHashCode` and `ToString` throw `NotSupportedException`, as those of its origin do. It composes with the interpreter's `PureQLFilteredSchemaDataSet` in either order: the condition of a filtered table is rewritten with the rest of the tree, and where the dataset is the outer one, a filtered table is read from PostgreSQL under its condition (see *Known gaps* for a condition PostgreSQL cannot compute).

## What runs in PostgreSQL

Only what PostgreSQL computes exactly as the specification's **Semantics** is rewritten; everything else is left as it is, refused by the provider and run in memory.

| PureQL | PostgreSQL |
|---|---|
| Window functions (`PureQLWindows.Over`) | `PostgreSqlWindows.Over`: `OVER (PARTITION BY ... ORDER BY ... frame)`, nulls first ascending, strings by code point, peers by every sort key |
| `rowNumber`, `rank`, `denseRank`, `ntile` | `ROW_NUMBER`, `RANK`, `DENSE_RANK`, `NTILE` |
| `percentRank`, `cumulativeDistribution` | `RANK`, `CUME_DIST` and `COUNT` of the partition, divided in exact integer arithmetic and rounded once to 28 places; a sum, a difference or a product of one is rounded to 28 digits too |
| `previous`, `next` (offset, default) | `LAG`, `LEAD`, the default read in the current row for a missing row only |
| `count`, `sum`, `min`, `max`, `any`, `all` over a window | window aggregates, a predicate as `FILTER` |
| `average` over a window, also of dates and times | `SUM` and `COUNT` of the values over the window, divided in exact arithmetic and rounded once, half away from zero, to 28 digits |
| `first`, `last` over a window | `FIRST_VALUE`, `LAST_VALUE`: over the whole partition in any order; over a frame in the order of the window, its first keys, or the reverse of them |
| An aggregate of a group read under a condition on the group's key (a branch of `if`, an operand of `coalesce`, `and` or `or` after the first) whose selector or predicate may fail | the aggregate over the rows of the groups that read it: the condition as its `FILTER`, so that PostgreSQL, which computes every aggregate of every group, computes it for no other row |
| `first`, `last` of a selector that may fail (arithmetic, a function) | the selector computed once, from `first` and `last` of each value it reads, as PostgreSQL computes the selector of the aggregate for every row it sorts |
| `variancePopulation`, `varianceSample`, `covariancePopulation`, `covarianceSample`, `regressionSlope`, `regressionIntercept`, `regressionRSquared`, over a group, all rows or a window | `SUM`s of the values, their squares and products, exact numerics computed once in a derived table, and one quotient of them, truncated exactly with `%` and rounded once to 28 digits by `ROUND`; a result of 10^28 or more fails the statement (`bigint out of range`); a sum, a difference or a product of one is rounded to 28 digits too |
| Frames of rows | `ROWS BETWEEN n PRECEDING AND m FOLLOWING`; the whole partition is `UNBOUNDED` on both sides |
| Ranges of numbers, days, seconds, months | `RANGE BETWEEN` an offset or an interval; `"all"` over a key that may be null is a distance no two values are apart by (the largest decimal, also over integers, which are up to 2^64 − 1 apart), as `UNBOUNDED` would reach the null keys; towards smaller dates over such a key it is `UNBOUNDED`, with the rows whose key is null in a partition of their own |
| A range of days on one side and months on the other | the window before the row, the one after it and the row's peers, which are in both: a count or a sum is the two less the peers |
| Many windows in one query | the values of the rows held in shorter tuples, so that the columns of the derived tables keep names of their own within PostgreSQL's 63 characters |
| Recursive subqueries (`PureQLRecursion.Recursive`) | `PostgreSqlRecursion.WithRecursive` with the same `maxDepth`: a deeper row fails the statement |
| The order and the comparison of strings (`StringComparer.Ordinal` and `string.CompareOrdinal` in a tree, which the interpreter means by code point) | `PostgreSqlCollation.C`: `COLLATE "C"`, the order of code points, where the translator takes the two for the order of UTF-16 code units |
| `length`, `position`, `replace` | `LENGTH`, `STRPOS`, `REPLACE`, in code points |
| `substring`, `position` with a start | `SUBSTRING`, and `STRPOS` in the `SUBSTRING` from the start on; a start below 1 or a negative length, which PostgreSQL would count into the string, fails the statement when a row computes it |
| `trim`, `trimStart`, `trimEnd` of removables that are literals or parameters of one code point each | `BTRIM`, `LTRIM`, `RTRIM` |
| `concatWith` | each value that is not null after a separator, joined with `\|\|`, less the first separator |
| `padStart`, `padEnd` to a literal or parameter `length` up to 1000, with a `fill` that reads no row | the padding written in the statement, as much of it as the operand is short of: `SUBSTRING('00000', 1, GREATEST(5 - LENGTH(x), 0)) \|\| x` |
| `asString` of an `integer` or a `uuid` | `CAST(... AS text)` |
| `asString` of a `boolean`, `date`, `time` or `datetime` | `CASE`, and the parts `EXTRACT`ed and written with their zeros, so that no setting of the session (`DateStyle`, `TimeZone`) changes the text; a year outside 0001 to 9999, which PostgreSQL's dates reach, fails the statement |
| `asString` of a `decimal` | the value rounded as the specification rounds it, `RTRIM(RTRIM(CAST(ROUND(x, 28) AS text), '0'), '.')`; the arithmetic of its operand (`add`, `subtract`, `multiply`, `divide`, `sum`, `average`, `abs`, `round`) is computed again, every result rounded once to 28 digits and failing from 10^28 on |
| `asInteger`, `asDecimal`, `asBoolean`, `asDate`, `asTime`, `asDatetime`, `asUuid` of a `string`, and their `tryAs...` | a cast (`TO_DATE` for a date) under a `CASE` that holds only for the one spelling of the type's literal, checked with `RTRIM`, `REPLACE`, `SUBSTRING`, `LENGTH` and `LIKE`; any other text is `NULL` for `tryAs...` and fails the statement for `as...`, only where a row evaluates it |
| `modulo`, `integerDivide` | numeric `%`, exact, and an exact division of a multiple |
| `round`, `truncate` with `digits` | `ROUND` to the places, less the zeros it fills them with, which can be more digits than a decimal is read with (scaled by a power of ten below 0, a result of 10^28 or more failing the statement), the operand less its remainder; the power of ten of `digits` a row computes is the exact product of the powers of its bits |
| `quarter`, `dayOfWeek`, `microsecond`, `startOfYear` ... `startOfSecond` without a zone | built from `EXTRACT`ed parts with `MAKE_DATE`, `MAKE_TIME`, `MAKE_TIMESTAMP`, a datetime of the kind `Utc`, as every datetime of a tree is |
| `week`, `weekYear` without a zone | the day of the year and the year of the Thursday of the ISO week, a whole number of weeks after 0001-01-04 |
| `dateDiffMonths`, `datetimeDiffMonths` without a zone | the calendar months between the two in integers, less one when the earlier plus that many months (`INTERVAL '1 month'`) is past the later |
| `timeFromParts` | `MAKE_TIME` of the hour and the minute, which fails for a part out of its range (also a second below 0, or 60 once rounded), plus the second rounded to the microsecond as an interval of whole microseconds |

A function whose operands read no row (literals and parameters) is not rewritten: the translator computes such a part of a tree in .NET before it writes the statement, where a BCL shape has .NET's meaning (`string.Length` counts UTF-16 units, `IndexOf` and `ToString` follow the culture), so it is left the interpreter's own function, which the translator then calls. The remainder of two such integers is the interpreter's `Modulo` for the same reason (`long.MinValue % -1` overflows in .NET).

Left in memory on purpose, as PostgreSQL computes them otherwise:

- over a window: `countDistinct` and `concatAll`; `first` and `last` with a predicate, or over a frame in an order its rows are not in; and `average` of quotients (a `divide`, an `average` over a group or over all rows, a `round` to negative or computed or a `truncate` to computed `digits`), computed in its selector or read from the rows below it, as PostgreSQL's quotients have other digits;
- `standardDeviationPopulation`, `standardDeviationSample` and `correlation`, which need a square root rounded once to 28 digits (the translator writes a root over double precision only), and `median`, the percentiles and `mode`;
- a statistic of values computed with a `divide` or an `average`, or with a `round` to negative or computed or a `truncate` to computed `digits`, which divide too, in its operand or in a subquery it reads: PostgreSQL holds a quotient in up to 29 digits (*Known gaps*), and the statistic would end in another digit;
- a range of a distance PostgreSQL cannot subtract from every date (its timestamps end in 4714 BC) and that is shorter than the calendar;
- a window read lazily (in a branch of `if`, in an operand of `coalesce`, `and` or `or` after the first) that aggregates, or takes `previous` or `next` of, what may fail (arithmetic, a function): PostgreSQL computes a window function for every row, also for the rows that do not evaluate it, where the specification raises an error only if an operation is evaluated (unless every row evaluates the same function elsewhere in the expression);
- likewise an aggregate read lazily whose selector or predicate may fail, where it is over all rows (`over: "all"`, a total query) or the condition reads an aggregate (`if(greaterThan(count(), 1), sum(...), 0)`), unless the same aggregate is computed where every group or row evaluates it; and `first` or `last` whose selector reads a subquery;
- `upper`, `lower`, `foldCase`, `removeDiacritics` (PostgreSQL maps case by its collation), the regular expressions (another dialect), and what the translator has no shape for: `splitPart`, `repeat`, `reverse`, `padStart` and `padEnd` to a computed length or with a computed fill, and `trim` of a computed removable or of one of several code points (`BTRIM` takes a set of characters, not strings);
- a sum, a difference or a product of decimals read from a text, of statistics or of ratios (`percentRank`, `cumulativeDistribution`), which PostgreSQL holds with more digits than a decimal is read with, where rounding it in the statement would repeat a value more than 150 times (a sum of five operands, a decimal read from a text the query writes), or where its operand is a column of a recursion that computes such a decimal;
- `asString` of a decimal whose digits in PostgreSQL are not the specification's and cannot be computed again: a quotient, an average or arithmetic over arithmetic that a subquery (or the rows of a window or a recursion) has computed, a statistic, `first` or `last`, `truncate` to `digits`, a rounding to computed `digits`, a function left in memory, and arithmetic so deep that its text would repeat a value more than 150 times, also inside a text it reads, which `asDecimal` reads some twenty times (a sum of five operands, an average of quotients, a decimal read from the text of a quotient);
- powers, roots, logarithms and trigonometry (correctly rounded to 28 digits in the specification);
- `round` of an integer and `truncate` with a `digits` parameter bound to null, and the parts and periods, the months between, the month arithmetic and the datetime from parts of a time zone;
- a recursive subquery with a `maxDepth` below 1, which the interpreter fails whatever its rows, and a window or a recursion whose frame, buckets, offset or depth reads a row, or a window whose lambdas are not written in place (hand-written LINQ only).

Over the 386 samples of `PureQL.CSharp.Model.Samples` 0.1.0-preview.5.0.0, stored in PostgreSQL, the provider 0.1.0-preview.1.0.0 refuses 187 on its own and 108 through this dataset.

## Known gaps

- Decimal arithmetic in PostgreSQL is not rounded to the specification's 28 digits ([#19](https://github.com/kudima03/Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL/issues/19)). `add`, `subtract`, `multiply` and `sum` are PostgreSQL's exact numeric, and the translator rounds `divide` and `average` to the places of a `System.Decimal` (28 places up to 7.9, 29 digits below 7.9 x 10^k), where the specification rounds every result half away from zero to 28 digits and fails one of magnitude 10^28 or more. A selected result is right, since the interpreter rounds what it reads; a result a filter, `having` or an order compares is not, nor a sum or a product an average over a window is taken of: `multiply(0.0000000000000000000000000001, 0.1)` is above 0, `divide(4, 3)` is not `1.333333333333333333333333333`, and `multiply(9999999999999999999999999999, 2)` does not fail. The text of a decimal is right too: `asString` computes its operand again, rounded at every operation, or runs in memory. (What a subquery computes from a `double precision` cell of more than 28 decimal places, which the interpreter rounds as it reads it, is computed from the unrounded cell, also in a text.) Rounding in the statement takes the value twice, `ROUND(x, 29 - LENGTH(CAST(TRUNC(ABS(x)) * 10 AS text)))`, and a check of its magnitude, so without naming `x` once, as the translator does for the quotients it fits, every nested operation repeats its operands four times (a sum of 30 levels grows past ten million nodes); and a quotient the translator has already rounded cannot be rounded again to the right digit. Arithmetic over several quotients can also differ from the in-memory result in its last digit: 3 of the 386 samples do. A statistic is a function of its operands as PostgreSQL holds them, rounded to 28 decimal places: over operands that are products or sums of more than 28 digits it can differ in its last digit too.
- PostgreSQL computes the aggregates of a grouped query's columns and order for every group, also for those `having` removes, where the specification evaluates them only for the groups it keeps: `having: greaterThan(count(), 1)` with a column `sum(integerDivide(10, n))` fails with a division by zero in a group of one row whose `n` is 0, and returns the other groups in memory. Keeping such a query in memory would keep there most grouped queries with `having` and arithmetic in an aggregate.
- `new PureQLPostgreSqlSchemaDataSet(new PureQLFilteredSchemaDataSet(...))`: a query that runs in memory reads a filtered table from PostgreSQL under its condition, so a condition PostgreSQL cannot compute even rewritten (`upper(label) = 'APPLE'`) fails that query with `NotSupportedException`, as enumerating the filtered table itself does. The interpreter filters the stored rows in memory for its own filtered table only, which it does in the other order: `new PureQLFilteredSchemaDataSet(new PureQLPostgreSqlSchemaDataSet(...), ...)`.

## Dependencies

- `Pure.RelationalSchema.Storage.PureQL.Projection` 0.1.0-preview.8.0.0
- `Linq.Expressions.Translation.PostgreSql` 0.1.0-preview.0.11.4
- `Pure.Collections.Generic`, `Pure.RelationalSchema.HashCodes`

## Target framework

- .NET 11
