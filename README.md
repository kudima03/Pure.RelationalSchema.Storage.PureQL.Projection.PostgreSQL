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
| `add`, `subtract`, `multiply`, `divide` of decimals, `sum` and `average`, wherever a query reads them | PostgreSQL's exact numerics (`PostgreSqlNumeric`), rounded once at every operation, half away from zero, to 28 digits, in a subquery that names the exact value once: `(SELECT ... ROUND(v.x, ...) FROM (SELECT a * b AS x OFFSET 0) AS v)`; an average is the sum divided by the number of its values; a result of 10^28 or more fails the statement. Nothing is rounded where a result cannot have more than 28 digits: an integer (19 digits) plus, minus or times another or a short constant or parameter |
| `percentRank`, `cumulativeDistribution` | `RANK`, `CUME_DIST` and `COUNT` of the partition, divided exactly and rounded once to 28 digits |
| `previous`, `next` (offset, default) | `LAG`, `LEAD`, the default read in the current row for a missing row only |
| `count`, `sum`, `min`, `max`, `any`, `all` over a window | window aggregates, a predicate as `FILTER` |
| `sum`, `average` of decimals over a window, also of dates and times | `SUM` and `COUNT` over the window in a derived table, and the rounding or the quotient over its rows; a rounded value a moving frame adds up is computed once for each row, in a derived table below |
| `first`, `last` over a window | `FIRST_VALUE`, `LAST_VALUE`: over the whole partition in any order; over a frame in the order of the window, its first keys, or the reverse of them |
| An aggregate of a group read under a condition on the group's key (a branch of `if`, an operand of `coalesce`, `and` or `or` after the first) whose selector or predicate may fail | the aggregate over the rows of the groups that read it: the condition as its `FILTER`, so that PostgreSQL, which computes every aggregate of every group, computes it for no other row |
| `first`, `last` of a selector that may fail (arithmetic, a function) | the selector computed once, from `first` and `last` of each value it reads, as PostgreSQL computes the selector of the aggregate for every row it sorts |
| `variancePopulation`, `varianceSample`, `standardDeviationPopulation`, `standardDeviationSample`, `covariancePopulation`, `covarianceSample`, `correlation`, `regressionSlope`, `regressionIntercept`, `regressionRSquared`, over a group, all rows or a window | `SUM`s of the values, their squares and products, exact numerics computed once in a derived table, and one quotient of them, or the root of one, rounded once to 28 digits |
| `median`, `percentileContinuous`, `percentileDiscrete`, `mode`, over a group or all rows | the values read by position from the sorted ones, `(ARRAY_AGG(x ORDER BY x DESC NULLS LAST))[position]`, interpolated in exact numerics and rounded once to 28 digits (dates to the day, times and datetimes to the microsecond, half to the later); the mode is the first of the groups of equal values, `ORDER BY COUNT(*) DESC, x`. Not `PERCENTILE_CONT`, which is of double precision, nor `MODE()`, which does not take the least of several |
| The same over a window | the frame as an array, `ARRAY_AGG(x) OVER (...)`, in a derived table, and the statistic over `UNNEST` of it: no frame form of a newer PostgreSQL is needed. A whole partition is sorted once, and every row reads the statistic of its first one |
| `power`, `sqrt`, `exp`, `ln`, `log10`, `log`, `sin`, `cos`, `tan`, `asin`, `acos`, `atan`, `atan2` | `PostgreSqlNumeric`: PostgreSQL's own functions of numerics to more digits than the result has, computed again to still more where those do not decide its last one, and rounded once to 28 digits; an operand outside the domain of the function, or a result of 10^28 or more, fails the statement |
| Frames of rows | `ROWS BETWEEN n PRECEDING AND m FOLLOWING`; the whole partition is `UNBOUNDED` on both sides |
| Ranges of numbers, days, seconds, months | `RANGE BETWEEN` an offset or an interval; `"all"` over a key that may be null is a distance no two values are apart by (the largest decimal, also over integers, which are up to 2^64 − 1 apart), as `UNBOUNDED` would reach the null keys; towards smaller dates over such a key it is `UNBOUNDED`, with the rows whose key is null in a partition of their own |
| A range of days on one side and months on the other | the window before the row, the one after it and the row's peers, which are in both: a count or a sum is the two less the peers |
| Many windows in one query | the values of the rows held in shorter tuples, so that the columns of the derived tables keep names of their own within PostgreSQL's 63 characters |
| Recursive subqueries (`PureQLRecursion.Recursive`) | `PostgreSqlRecursion.WithRecursive` with the same `maxDepth`: a deeper row fails the statement |
| The order and the comparison of strings (`StringComparer.Ordinal` and `string.CompareOrdinal` in a tree, which the interpreter means by code point) | `PostgreSqlCollation.C`: `COLLATE "C"`, the order of code points, where the translator takes the two for the order of UTF-16 code units |
| `length`, `position`, `replace` | `LENGTH`, `STRPOS`, `REPLACE`, in code points |
| `substring`, `position` with a start | `SUBSTRING`, and `STRPOS` in the `SUBSTRING` from the start on; a start below 1 or a negative length, which PostgreSQL would count into the string, fails the statement when a row computes it |
| `trim`, `trimStart`, `trimEnd` of removables that are literals or parameters | `BTRIM`, `LTRIM`, `RTRIM` of removables of one code point each; of longer ones `REGEXP_REPLACE` of a run of them at the end of the text, `'^(?:a(?!b)\|ab)+'`, each only where no longer one matches |
| `concatWith` | each value that is not null after a separator, joined with `\|\|`, less the first separator |
| `splitPart` | `SPLIT_PART`, from the end for a negative `index`; the index 0 fails the statement when a row computes it |
| `repeat` | `REPEAT`; a negative `count`, which PostgreSQL would take for 0, fails the statement when a row computes it |
| `padStart`, `padEnd` | `LPAD(x, GREATEST(length, LENGTH(x)), fill)`, `RPAD(...)`, which never cut the operand |
| `upper`, `lower`, `foldCase` | `UPPER`, `LOWER` and `CASEFOLD` of the text `COLLATE "pg_unicode_fast"`: Unicode's full mappings with the final sigma and no language, whatever the locale of the database. PostgreSQL 18 or later (see *Known gaps*) |
| `removeDiacritics` | `NORMALIZE(REGEXP_REPLACE(NORMALIZE(x, NFD), '[...]', '', 'g'), NFC)`, the ranges of the nonspacing marks written in the pattern |
| `asString` of an `integer` or a `uuid` | `CAST(... AS text)` |
| `asString` of a `boolean`, `date`, `time` or `datetime` | `CASE`, and the parts `EXTRACT`ed and written with their zeros, so that no setting of the session (`DateStyle`, `TimeZone`) changes the text; a year outside 0001 to 9999, which PostgreSQL's dates reach, fails the statement |
| `asString` of a `decimal` | the text of the value, `RTRIM(RTRIM(CAST(ROUND(x, 28) AS text), '0'), '.')` |
| A decimal read from a `double precision` or a `real` cell | the cell's text as a `numeric`; one closer to 0 than 10^-12, which can have more than the 28 places of a decimal, rounded half to even as the interpreter reads it |
| `asInteger`, `asDecimal`, `asBoolean`, `asDate`, `asTime`, `asDatetime`, `asUuid` of a `string`, and their `tryAs...` | a cast (`TO_DATE` for a date) under a `CASE` that holds only for the one spelling of the type's literal, checked with `RTRIM`, `REPLACE`, `SUBSTRING`, `LENGTH` and `LIKE`; any other text is `NULL` for `tryAs...` and fails the statement for `as...`, only where a row evaluates it |
| `modulo`, `integerDivide` | numeric `%`, exact, and an exact division of a multiple |
| `round`, `truncate` with `digits` | `ROUND` to the places (scaled by a power of ten below 0, a result of 10^28 or more failing the statement), the operand less its remainder; the power of ten of `digits` a row computes is the exact product of the powers of its bits |
| `quarter`, `dayOfWeek`, `microsecond`, `startOfYear` ... `startOfSecond` without a zone | built from `EXTRACT`ed parts with `MAKE_DATE`, `MAKE_TIME`, `MAKE_TIMESTAMP`, a datetime of the kind `Utc`, as every datetime of a tree is |
| `week`, `weekYear` without a zone | the day of the year and the year of the Thursday of the ISO week, a whole number of weeks after 0001-01-04 |
| `dateDiffMonths`, `datetimeDiffMonths` without a zone | the calendar months between the two in integers, less one when the earlier plus that many months (`INTERVAL '1 month'`) is past the later |
| The parts, `asDate` and `asTime` of a datetime in a time zone | those of `(x AT TIME ZONE 'UTC') AT TIME ZONE 'Europe/Berlin'` |
| `startOfYear` ... `startOfMinute`, `datetimeAddMonths`, `asDatetime` and `datetimeFromParts` in a time zone | the first instant at which the clocks of the zone show the local time or a later one, in a subquery that names the local time and the zone once: PostgreSQL's own reading of a local time that occurs twice is the last instant, and of one that never occurs another |
| `datetimeDiffMonths` in a time zone | the calendar months between the two local times, less one, plus one for each of the last two months whose local time is reached, over one-row derived tables that name the instants and their local times |
| `timeFromParts` | `MAKE_TIME` of the hour and the minute, which fails for a part out of its range (also a second below 0, or 60 once rounded), plus the second rounded to the microsecond as an interval of whole microseconds |

A function whose operands read no row (literals and parameters) is not rewritten: the translator computes such a part of a tree in .NET before it writes the statement, where a BCL shape has .NET's meaning (`string.Length` counts UTF-16 units, `IndexOf` and `ToString` follow the culture), so it is left the interpreter's own function, which the translator then calls. The remainder of two such integers is the interpreter's `Modulo` for the same reason (`long.MinValue % -1` overflows in .NET).

A time zone is one of the specification's names. A literal or a parameter is checked before the statement is written; a zone a row computes is looked up in the statement in the list of the 445 names (8.5 KB of it, once in each function), as PostgreSQL also reads `US/Eastern`, `europe/berlin` or `GMT`. A text that names no zone fails the statement, for the rows that reach it, and so does a local time or an instant outside the years 0001 to 9999.

Left in memory on purpose, as PostgreSQL computes them otherwise:

- over a window: `countDistinct` and `concatAll`, `min` and `max` of strings, and `first` and `last` with a predicate, or over a frame in an order its rows are not in;
- a range of a distance PostgreSQL cannot subtract from every date (its timestamps end in 4714 BC) and that is shorter than the calendar;
- a window read lazily (in a branch of `if`, in an operand of `coalesce`, `and` or `or` after the first) that aggregates, or takes `previous` or `next` of, what may fail (arithmetic, a function): PostgreSQL computes a window function for every row, also for the rows that do not evaluate it, where the specification raises an error only if an operation is evaluated (unless every row evaluates the same function elsewhere in the expression);
- likewise an aggregate read lazily whose selector or predicate may fail, where it is over all rows (`over: "all"`, a total query) or the condition reads an aggregate (`if(greaterThan(count(), 1), sum(...), 0)`), unless the same aggregate is computed where every group or row evaluates it; and `first` or `last` whose selector reads a subquery;
- the regular expressions (another dialect), `reverse` (the translator has no shape for `REVERSE`), and `trim`, `trimStart` and `trimEnd` of a removable a row computes, or of more than about a thousand code points of removables of several each; `repeat` and the paddings to a literal or parameter count or length above 268,435,454, the code points of the longest text PostgreSQL holds whatever they are;
- `round` of an integer and `truncate` with a `digits` parameter bound to null;
- `datetimeDiffMonths` in a time zone of operands that read a function of a zone themselves, over a key or an aggregate of a group, a window function or a set operation: PostgreSQL finds no computed key in a subquery, so the operands would be written dozens of times, in a statement of megabytes;
- a recursive subquery with a `maxDepth` below 1, which the interpreter fails whatever its rows, and a window or a recursion whose frame, buckets, offset or depth reads a row, or a window whose lambdas are not written in place (hand-written LINQ only).

Over the 386 samples of `PureQL.CSharp.Model.Samples` 0.1.0-preview.5.0.0, stored in PostgreSQL, the provider 0.1.0-preview.1.0.0 refuses 187 on its own and 25 through this dataset. Every other one gives exactly the text of every cell the interpreter gives in memory.

## Known gaps

- `upper`, `lower` and `foldCase` need PostgreSQL 18. On an older server a query with one of them fails, with the SQLSTATE 42704 (no collation `pg_unicode_fast`) or 42883 (no function `casefold`), and does not run in memory: the server is not asked for its version before the statement. `removeDiacritics` runs on every supported version.
- The interpreter maps case with the data of Unicode 16.0, and PostgreSQL with that of its own version, which the specification leaves open. PostgreSQL 18 (Unicode 16.0) gives the interpreter's text for every code point and around every sigma. PostgreSQL 19 (Unicode 17.0) also maps what Unicode 17.0 added: `upper` maps U+A7CF, U+A7D3, U+A7D5 and U+16EBB to U+16ED3, and `lower` and `foldCase` map U+A7CE, U+A7D2, U+A7D4 and U+16EA0 to U+16EB8, which the interpreter keeps; and beside a capital sigma `lower` reads the letters and marks of Unicode 17.0, and U+0295, by their new properties, which may change the choice between `σ` and `ς`. Every other text is the same. `removeDiacritics` and `normalize` depend on the version in the same way in memory too, where they follow the ICU library of the host.
- The rounding of every operation costs time where a query computes millions of decimals. Over 50,000 rows in PostgreSQL 18, a filter on a product of two columns takes 1.6 times as long as with exact numerics left unrounded, a grouped sum of products 1.5 times, an average 1.8 times; a sum of a column, arithmetic of integers and a comparison of columns take the same time.
- `median`, the percentiles and `mode` over a frame that moves or grows sort the frame of every row, so they cost the rows times the size of the frame. Over 30,000 rows, a median of the last 7 takes 0.4 s, of the last 101 2.4 s, and of all the rows before in partitions of 1,000 5.2 s; in memory 0.3 s, 0.6 s and 1.9 s. Over a whole partition it takes 0.3 s, and 3.5 s in memory. A frame is an array of at most 1 GB.
- PostgreSQL computes the aggregates of a grouped query's columns and order for every group, also for those `having` removes, where the specification evaluates them only for the groups it keeps: `having: greaterThan(count(), 1)` with a column `sum(integerDivide(10, n))` fails with a division by zero in a group of one row whose `n` is 0, and returns the other groups in memory. Keeping such a query in memory would keep there most grouped queries with `having` and arithmetic in an aggregate.
- The rules of a time zone are those of the server's time zone database in PostgreSQL, and those of the client's where the interpreter computes them, so the two agree where both are the same release (tzdata 2026f in the `postgres` images 18.7 and 19.0 and in Ubuntu 26.04) in the same packaging (Debian and Ubuntu keep the history before 1970 that others merge). A server whose database lacks a name of the specification fails the statement (`America/Coyhaique`, before 2025b). With the same files the interpreter still differs from them, and PostgreSQL has the database's offset: before 1951 in 99 zones, as the interpreter's table of the offsets that are not whole minutes is of the other packaging; from 2037-10-28 around the changes of `Africa/Cairo`, from 2038 of `America/Santiago`, `America/Nuuk`, `America/Scoresbysund` and `Asia/Jerusalem`, from 2086 of `Asia/Gaza` and `Asia/Hebron`, by rules .NET misreads; and in 11 zones of the southern summer in the last hours of 2037-12-31 and 9999-12-31. Every other offset of the 445 zones from 0001 to 9999 is the same.
- `new PureQLPostgreSqlSchemaDataSet(new PureQLFilteredSchemaDataSet(...))`: a query that runs in memory reads a filtered table from PostgreSQL under its condition, so a condition PostgreSQL cannot compute even rewritten (one with a `trim` of a computed removable) fails that query with `NotSupportedException`, as enumerating the filtered table itself does. The interpreter filters the stored rows in memory for its own filtered table only, which it does in the other order: `new PureQLFilteredSchemaDataSet(new PureQLPostgreSqlSchemaDataSet(...), ...)`.

- PostgreSQL holds a text of 1 GB at most, and pads one to 268,435,454 code points at most: a longer one that `repeat`, `padStart` or `padEnd` of a count or a length a row computes asks for fails the statement, where .NET holds up to 1,073,741,791 UTF-16 units. The specification leaves the longest string open.

## Dependencies

- `Pure.RelationalSchema.Storage.PureQL.Projection` 0.1.0-preview.8.0.0
- `Linq.Expressions.Translation.PostgreSql` 0.1.0-preview.0.12.0
- PostgreSQL 18 or later. A statement may use what it introduced (the collation `pg_unicode_fast` and the function `CASEFOLD` for `upper`, `lower` and `foldCase`): on an older server such a query fails, it does not run in memory
- `Pure.Collections.Generic`, `Pure.RelationalSchema.HashCodes`

## Target framework

- .NET 11
