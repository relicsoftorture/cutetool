# 3.48.19 — Transparent WinRust media bar
- Remove the WinRust media widget's dark backing and border; retain the same outlined song/artist text and media controls as the Explorer widget.
- Preserve drag, playback and adjacent placement. A visually imperceptible 1/255 alpha is retained for Windows layered-window hit-testing.
- Regression checks verify blank pixels have no visible backing, controls/text remain visible, and both desktop engines render identically.
