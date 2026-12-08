# qpdf for aestoys

`dist\qpdf.exe` turns PDF pages for the right-click **Rotate** menu (`aestoys.exe --rotate`,
Features/Tools/Rotate.cs). It is one static exe (static CRT, native crypto, zlib and libjpeg-turbo
linked in), so nothing else has to sit next to it.

## Source

- Upstream: https://github.com/qpdf/qpdf, release 12.4.3 (`ef1d5e74` "Prepare 12.4.3 release",
  tag `v12.4.3`).
- Local clone: `%USERPROFILE%\src\forks\qpdf`, branch `aestoys`. `aestoys.patch` here is that branch
  as `git format-patch ef1d5e74..aestoys`; apply it with `git am`.
- Libraries: qpdf's prebuilt static libraries, the 2026-11-26 zip from
  https://github.com/qpdf/qpdf/releases/tag/vcpkg-cache-v1 (libjpeg-turbo 3.2.1#1, zlib 1.4). Unpack
  `vcpkg\installed\x64-windows-static` into the clone. The 2026-12-03 zip has the same libjpeg-turbo
  and zlib (only openssl differs, which this build does not use), so 12.4.3 kept these libraries.
- Build: `build.ps1` (VS 2022 Build Tools with its CMake and Ninja).

## Changes on top of upstream

Open pull requests, cherry-picked as they are:

| PR | What it fixes |
| --- | --- |
| #1825 | Copying pages copied a shared form field's whole tree once per page (#1792) |
| #1797 | Encrypted PDFs with trailing data were treated as not needing a password (#1793) |
| #1705 | `compressible()` threw a logic_error on out-of-range object ids (#1702) |
| #1703 | A failed copyForeignObject broke every later copy into the same file |

Merged upstream and so no longer carried: #1826 (JSON input with inline object streams lost its
place in the input), part of 12.4.3. The other four were still open on 2026-12-08.

aestoys' own fixes for open issues:

- **#1804** Small valid files with high, sparse object numbers (xref subsections or `/Index`) were
  rejected because ids were capped at file size / 3. Ids that a well-formed xref section lists
  explicitly may now go up to 2^20 (xref stream entries up to the stream's `/Size`); everything
  else keeps the old cap, so damaged files still get their "impossibly large id" warnings.
- **#1782** "unable to find /Root dictionary" when the trailer's `/Root` generation differs from
  the xref's. If the xref has that object number with exactly one other generation, qpdf now uses
  the object whose header matches the trailer, or else the xref's object, with a warning.

Left out: feature PRs, refactors, CI/installer changes; #1731 (direct object cycles), which
changes API and is still under review upstream; and #1704, which changes an exception type without
updating qpdf's own test for it.

## Tests

qpdf's full test suite passes on this build (12.4.3 + aestoys.patch, MSVC, Release, 2026-12-08):
7/7 ctest groups (check-assert, zlib-flate, compare-for-test, examples, libtests, fuzz and qpdf);
the qpdf group's only non-passes are the 4 cases qtest marks as expected failures. The qpdf group
is slow on Windows (about 9 hours here). To run it, clone with `core.autocrlf=false`
(the test PDFs break with CRLF line endings), build all targets, and run `ctest` with Git's
`usrin` on PATH for perl.

A configure that failed once (for example before vcvars was loaded) caches empty compiler flags;
a qpdf built without `/EHsc` then aborts with "re-entrant parsing detected" on damaged files.
build.ps1 always configures with `--fresh` for that reason.
