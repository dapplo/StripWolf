# StripWolf.PanelBench

A developer tool to measure the panel detection (guided reading) against real comics. The comics and their expected
panels are kept outside of the repository, they are usually not ours to share.

## Usage

```
dotnet run -c Release --project src/StripWolf/StripWolf.PanelBench -- "C:\path\to\Test-Comics" --stability
```

Instead of passing the folder, `STRIPWOLF_PANEL_TESTDATA` can be set. The OpenCV native runtime is only referenced on
Windows, like for StripWolf.Desktop.

For every `.cbz` / `.cbr` in the folder the tool:

1. Runs the detection on all pages.
2. Writes `_panelbench/<comic>/labels.html`, a label editor showing the detection (red, dashed) and the expected panels
   (green). Pages without labels are pre-filled with the detection, so mostly the boxes only need correcting.
3. Compares the detection with the expected panels of the reviewed pages in `<comic>.panels.json` (next to the comic).
4. Writes `_panelbench/report-<detector>.md` and appends a line to `_panelbench/history.csv`, so runs can be compared.

## Labelling

Open `labels.html` in Edge or Chrome, correct the panels of a page, put them in reading order and press Enter to mark
the page as reviewed. Only reviewed pages are scored. "Save labels" writes `<comic>.panels.json`, save it next to the
comic (preferred, it survives deleting `_panelbench`) or next to `labels.html`. The editor keeps a draft in the browser in case the page is closed before saving.

A page without panels (a cover, a splash page) is one panel covering the whole page (S).

## Metrics

- **Pages correct**: every expected panel is found (IoU of at least 0.5) and nothing extra is detected. The number and
  order of the panels matter, a few pixels more or less around a panel don't.
- **In reading order**: correct, and the panels come in the expected order.
- **Recall / precision**: per panel, a detected panel counts as found with an IoU of at least 0.5.
- **Stability** (`--stability`, needs no labels): the page is detected again scaled to 75% and 50% and re-compressed
  as JPEG, the result should practically be the same (same number of panels, IoU of at least 0.85).

## DCM772 (public domain test comics)

DCM772 has panel annotations for 772 pages of 27 public domain golden age comics from the
[Digital Comic Museum](https://digitalcomicmuseum.com) (Nguyen, Rigaud, Burie, "Digital Comics Image Indexing Based on
Deep Learning", J. Imaging 4(7):89, 2018). The dataset has no images and no stated licence for the annotations, so
neither is part of this repository:

1. Clone the annotations: `git clone https://gitlab.univ-lr.fr/crigau02/dcm-dataset`.
2. Download the comics from the Digital Comic Museum (free account) into a folder, keeping the original page names.
3. Write the label files next to them:
   `dotnet run -c Release --project src/StripWolf/StripWolf.PanelBench -- "C:\path\to\dcm-comics" --import-dcm "C:\path\to\dcm-dataset\groundtruth"`

The annotated panels have no reading order, the import puts them in order row by row (left to right), so "in reading
order" partly measures that rule. Pages annotated without panels (covers, text pages, ads) are not scored.

## ACBF copies of labelled comics

StripWolf uses the frames of an ACBF document (`*.acbf`, Advanced Comic Book Format) inside a comic archive as the
panels in guided mode instead of detecting them. To test that with real comics, write a CBZ copy of every labelled
comic with the reviewed labels as ACBF frames:

`dotnet run -c Release --project src/StripWolf/StripWolf.PanelBench -- "C:\path\to\comics" --export-acbf "C:\path\to\acbf-copies"`

The first page is the cover, every reviewed page gets its panels as rectangular frames in reading order, unreviewed
pages are left out of the ACBF document (StripWolf detects those). The copies contain the comics: keep them with the
comics, never commit them. The label editor can also save the ACBF document of one comic ("Save ACBF"), which then has
to be added to a CBZ of the comic by hand.

## Comparing detectors

`--detector <name>` selects the implementation, see `Detectors.cs`:

- `service` (default): `PanelDetectionService` as used by the app, with its caching.
- `gutter`: `GutterPanelDetector` directly, the gutter split only.
- `gutter-insets`: `GutterPanelDetector` with the search for panels drawn over a background panel (framed insets),
  the gutter split with insets only.
- `gutter-islands`: `gutter-insets` plus islands: a region holding several solid islands of content (framed panels,
  also with slanted gutters) is replaced by them. The detection the service uses.

A new implementation is added next to these, so it can be compared before the service switches to it.

The service used a different detection up to October 2026: 11.1% of the pages of the first labelled album were
correct and in reading order, against 94.4% with the gutter detection.

Each detector writes its own `report-<detector>.md`, `history.csv` has a line per run.
