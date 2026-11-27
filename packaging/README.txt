DataScene for Windows
=====================

Plots multi-dimensional test data from CSV files and SQLite databases: line, bar, scatter,
contour, box and heatmap charts with facets, filters, pivot tables, linked plots, calculated fields,
style templates, and exports (PNG, SVG, PDF, HTML, reports).

Projects (.dplot) are the same files as the Python version of DataScene uses: either app opens
the other's projects.


Requirements
------------
- Windows 10 version 1809 or later, or Windows 11 (64-bit).
- The Microsoft Edge WebView2 Runtime. It is part of Windows 11 and of up-to-date Windows 10.
  If it is missing, DataScene says so when it starts; IT can install the "Evergreen WebView2
  Runtime" from Microsoft.
- Nothing else: .NET is included in this folder.


Start
-----
Unzip the folder anywhere (it can be read-only) and run DataScene.exe.
File > Open demo project shows a sample: RF test results from a CSV file and a SQLite
database, with five plots.

DataScene keeps its settings, autosaves and error log in %LOCALAPPDATA%\DataScene.NET.


Command line
------------
datascene-cli.exe works on any .dplot file without opening the app:

  datascene-cli info    PROJECT
  datascene-cli export  PROJECT [--plot ID ...] [--format html|html-cdn] [--out DIR]
  datascene-cli report  PROJECT -o REPORT.html [--cdn] [--tables] [--plot ID ...] [--title TITLE]
  datascene-cli pivot   PROJECT --plot ID [-o TABLE.csv]

Example:  datascene-cli report Demo\demo.dplot -o report.html --tables
PNG, SVG and PDF are exported from the app (File > Export).

DataScene.exe also takes a project to open:  DataScene.exe path\to\project.dplot
