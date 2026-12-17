# Pinned test data for the C# ports (docs/ports/fonts.md, docs/ports/images.md). Sourced by tests/corpus/fetch.sh.
# Change a pin here and nowhere else.

# The Unicode Character Database: the properties the ports' tables are generated from (eng/unicode-tables.py) and
# the conformance tests (BidiTest.txt, LineBreakTest.txt, ...). The version HarfBuzz 14.1.0 and SheenBidi 3.0.0 carry.
UCD_VERSION=17.0.0
UCD_URL=https://www.unicode.org/Public/17.0.0/ucd/UCD.zip
UCD_SHA256=2066d1909b2ea93916ce092da1c0ee4808ea3ef8407c94b4f14f5b7eb263d28e

# PngSuite, Willem van Schaik's PNG test images: every colour type, bit depth and interlacing, odd sizes, the
# ancillary chunks, and files damaged on purpose. Its site serves plain HTTP only, so the checksum, taken on the
# first fetch (2026-11-26), is what says a later one is the same.
PNGSUITE_URL=http://www.schaik.com/pngsuite/PngSuite-2017jul19.tgz
PNGSUITE_SHA256=0294b244c95a8342c01b00010cf34abdcabc7c6a34fd0fe1bd963917537bfdc8
