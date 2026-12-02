# qpdf for aestoys

`dist\qpdf.exe` turns PDF pages for the right-click **Rotate** menu (`aestoys.exe --rotate`,
Features/Tools/Rotate.cs). It is one static exe (static CRT, native crypto, zlib and libjpeg-turbo
linked in), so nothing else has to sit next to it.

## Source

- Upstream: https://github.com/qpdf/qpdf, `main` at `534fa9a3` (after 12.4.2, so it already has the
  fixes merged since that release).
- Local clone: `%USERPROFILE%\src\forks\qpdf`, branch `aestoys`. `aestoys.patch` here is that branch
  as `git format-patch 534fa9a3..aestoys`; apply it with `git am`.
- Libraries: qpdf's prebuilt static libraries, `vcpkg-2026-11-26T04.35.27+00.00.zip` from
  https://github.com/qpdf/qpdf/releases/tag/vcpkg-cache-v1 (libjpeg-turbo 3.2.1, zlib 1.4). Unpack
  `vcpkg\installed\x64-windows-static` into the clone.
- Build: `build.ps1` (VS 2022 Build Tools with its CMake and Ninja).

## Changes on top of upstream

Open pull requests, cherry-picked as they are:

| PR | What it fixes |
| --- | --- |
| #1826 | JSON input with inline object streams lost its place in the input |
| #1825 | Copying pages copied a shared form field's whole tree once per page (#1792) |
| #1797 | Encrypted PDFs with trailing data were treated as not needing a password (#1793) |
| #1705 | `compressible()` threw a logic_error on out-of-range object ids (#1702) |
| #1703 | A failed copyForeignObject broke every later copy into the same file |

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

qpdf's full test suite passes on this build (MSVC, Release): check-assert, zlib-flate,
compare-for-test, examples, libtests, fuzz and qpdf. To run it, clone with `core.autocrlf=false`
(the test PDFs break with CRLF line endings), build all targets, and run `ctest` with Git's
`usrin` on PATH for perl.

A configure that failed once (for example before vcvars was loaded) caches empty compiler flags;
a qpdf built without `/EHsc` then aborts with "re-entrant parsing detected" on damaged files.
build.ps1 always configures with `--fresh` for that reason.
