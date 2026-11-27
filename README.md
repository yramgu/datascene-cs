# DataScene

DataScene plots multi-dimensional test data from CSV files and SQLite databases. It draws line, bar,
scatter, contour, box and heatmap charts, with facets, filters, pivot tables, linked plots, calculated
fields and style templates. It exports plots as PNG, SVG, PDF and HTML, and whole projects as HTML reports.

This is the Windows (.NET) version. Projects (`.dplot`) use the same file format as the Python version of
DataScene, so either app opens projects made in the other.

![DataScene main window](docs/images/main-window.png)

---

## Developer guide

### What you need

- Windows 10 version 1809 or later, or Windows 11 (64-bit)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Microsoft Edge WebView2 Runtime (included in Windows 11 and in up-to-date Windows 10)
- An editor: Visual Studio 2026 (it opens `DataScene.slnx`) or VS Code with C# Dev Kit
  (`datascene-cs.code-workspace`)

### Repository layout

| Path | What it holds |
|---|---|
| `src/DataScene.Core` | The engine: CSV/SQLite loading, the data pipeline, calculated fields, figures, exports, the project file format. It has no UI code. |
| `src/DataScene.App` | The desktop app: WPF hosting a Blazor WebView (`Components/*.razor`), with plotly.js in `wwwroot/`. Builds `DataScene.exe`. |
| `src/DataScene.Cli` | The command-line tool `datascene-cli.exe` (info, export, report, pivot). |
| `tests/` | xUnit v3 tests: `DataScene.Core.Tests` (engine and CLI, checked against `tests/golden/`) and `DataScene.App.Tests` (bUnit component tests). |
| `tools/` | Release build, startup benchmark, target-PC check, and comparison against the Python app. |
| `packaging/` | The README and third-party notices that ship with a release. |

### Build, run, test

```powershell
dotnet build DataScene.slnx

# Start the app (empty project)
dotnet run --project src/DataScene.App

# Start the app on a project, with one plot selected
dotnet run --project src/DataScene.App -- src/DataScene.App/Demo/demo.dplot --plot p1

# Command-line tool
dotnet run --project src/DataScene.Cli -- info src/DataScene.App/Demo/demo.dplot

# Tests (the solution uses Microsoft.Testing.Platform, see global.json)
dotnet test --project tests/DataScene.Core.Tests
dotnet test --project tests/DataScene.App.Tests
```

Debug builds keep the WebView developer tools enabled: right-click an empty part of the page and choose
**Inspect**. Release builds disable them.

The app stores its settings, autosaves and error log in `%LOCALAPPDATA%\DataScene.NET`.

### Release build

```powershell
tools\build-release.ps1            # add -SkipTests to skip the test run
```

The script runs the tests, publishes the app and the CLI as one self-contained `win-x64` folder,
smoke-tests the exports, and measures startup time. It writes its output to `artifacts\`:

- `DataScene-<version>-win-x64\`: the release folder
- `DataScene-<version>-win-x64.zip`: the same folder, zipped
- `DataScene-<version>-release.md`: the report

The version number comes from `<Version>` in `src/DataScene.App/DataScene.App.csproj`.

Other scripts:

- `tools\check-target-pc.ps1`: run it on a user's PC to check whether the release can run there
  (Windows version, WebView2, IT policies).
- `tools\bench-startup.ps1 -Exe <path>\DataScene.exe`: measure startup time.
- `tools\compare_with_python.py`: compare the CLI output with the Python app's on the same projects.

---

## User guide

### Install and start

1. Unzip `DataScene-<version>-win-x64.zip` anywhere. The folder can be read-only and needs no installer.
2. Run `DataScene.exe`, or drop a `.dplot` file on it to open that project.
3. To see an example, choose **File › Open demo project**. It contains RF test results from a CSV file
   and a SQLite database, with five plots.

If DataScene says the WebView2 Runtime is missing, ask IT to install the *Evergreen WebView2 Runtime*
from Microsoft.

### The main window

![Main window](docs/images/main-window.png)

| Area | What it does |
|---|---|
| **Data panel** (left) | Lists the data sources and their fields. A badge shows each field's type (`date`, `abc`, `123`). Dimensions are shown in blue and measures in green. A tag on a field shows where the current plot uses it (X, Y, Color, Filter). |
| **Plot area** (centre) | Shows the plots, one per tab or all of them in a grid. |
| **Table panel** (below the plot) | Shows the plot's **Pivot table** or its **Data rows**. **Copy** puts the table on the clipboard so you can paste it into Excel; **Save as CSV…** writes it to a file. |
| **Plot settings** (right) | Sets the active plot's title, dataset, chart type, fields, filters and style. |
| **Status bar** | Shows the dataset and its row count, warnings, the layout, and whether there are unsaved changes. |

### 1. Add a data source

Click **Add data source** on the toolbar, or choose **Data › Add data source…**.

![Add data source dialog](docs/images/add-source.png)

- **CSV file**: choose the file. DataScene detects the delimiter, the decimal separator and the encoding.
  Check the preview, and if a column was detected with the wrong type, change it in the drop-down above
  that column.
- **SQLite database**: choose the database file, then pick a table, or choose **Run an SQL query** and
  write a `SELECT` statement.

A project can use any number of sources. To reload all sources after the files change, press `F5`.
Right-click a source to add a calculated field to it, reload all sources, or remove it.

### 2. Build a plot

Click **New plot** (`Ctrl+T`), then use the **Plot settings** panel:

1. **Chart type**: Scatter, Bar, Contour or Line. **More** lists the Box and Heatmap charts too.
2. **Fields**:
   - **X**: the field on the horizontal axis.
   - **Y**: the measure on the vertical axis, and how values are combined for each X value: mean,
     median, sum, min, max or count. Scatter and box plots show the raw values, so they don't combine them.
   - **Color**: draws one series per value of this field. Heatmap and contour plots call this field **Rows**.
   - **Facet**: draws one small plot per value of this field.
   - **Hover**: extra fields to show in the tooltip when you point at a data point.

   You can also drag a field from the Data panel and drop it on X, Y, Color, Facet or a Filters box.
3. **Style**: set the axis titles, text size, legend position, color map (heatmap and contour), gridlines,
   a Y axis that starts at zero, or a logarithmic Y axis. Use the **⋯** menu next to **Template** to apply
   a style to all plots, save it as a template, or choose the template that new plots use.

![Heatmap of FAIL counts](docs/images/heatmap.png)

To manage plots, use **Duplicate** (`Ctrl+D`) and **Delete** on the toolbar. To rename a plot, double-click
its tab or press `F2`. Drag tabs to reorder them.

### 3. Filter the data

The **Filters** section has two boxes:

- **Dataset filters** apply to every plot that uses the dataset.
- **Plot filters** apply to the current plot only.

Drop a field on a box, or choose one from **+ Add filter…**. Each filter is one of these kinds:

- **is one of**: a checkbox for each value, with **All** and **None** buttons
- **between**: a numeric or date range
- **contains**: a text match

### 4. Compare plots: grid layout and linked plots

**Layout › Grid** (`Ctrl+2`) shows all plots side by side. **Tabs** (`Ctrl+1`) shows one plot at a time.

![Grid layout](docs/images/grid-layout.png)

Turn on **Link plots** (`Ctrl+L`) to cross-filter. When you click a category or a legend entry in one plot,
the other plots of the same dataset show only that value. The active filter appears as a chip on the
toolbar; click its **×** to clear it.

### 5. Add calculated fields

To create a field from an expression, choose **Data › Add calculated field…**, or right-click a source in
the Data panel.

![Calculated field dialog](docs/images/calc-field.png)

As you type, the dialog shows the result's type, range and a few example values, or the error. You can
double-click a field or a function to insert it into the expression. Some examples:

```text
undb(tx_power_dBm)                 dBm → mW
evm_pct * 10                       arithmetic
where(result == "FAIL", 1, 0)      conditions
str(band) + "/" + str(temp_C)      text
```

The available functions include `abs`, `sqrt`, `log`, `log10`, `exp`, `db`, `undb`, `round`, `floor`,
`ceil`, `min`, `max`, `where`, `num`, `str`, `missing`, `fill`, and the date parts `year`, `month`, `day`
and `hour`. A calculated field is marked **ƒ** in the Data panel. Double-click it to edit it.

### 6. Export

Click **Export…** (`Ctrl+E`), or choose **File › Export all plots / report…** (`Ctrl+Shift+E`).

![Export dialog](docs/images/export.png)

- **Active plot** or **All plots**: PNG, SVG, PDF or interactive HTML. For PNG you can set the size and a
  scale factor.
- **Report**: all plots on one interactive HTML page, optionally with each plot's pivot table. You can
  embed plotly.js in the file, so the report works offline (it adds about 3.5 MB), or load it from a CDN,
  which gives a smaller file but needs internet access to view.

To paste a plot into an email or a slide, use **Edit › Copy plot as image** (`Ctrl+Shift+C`).

### Saving, undo and recovery

- **Save** (`Ctrl+S`) and **Save as…** (`Ctrl+Shift+S`) write a `.dplot` project. **File › Open recent**
  lists the projects you used last.
- **Undo** (`Ctrl+Z`) and **Redo** (`Ctrl+Y`) cover every change. **Edit › Undo history…** lists them.
- Unsaved work is autosaved every minute. If DataScene closes without saving, it offers to restore your
  work the next time you open the project.

### Command line

`datascene-cli.exe` ships next to the app and works on `.dplot` files without opening the app:

```text
datascene-cli info    PROJECT
datascene-cli export  PROJECT [--plot ID ...] [--format html|html-cdn] [--out DIR]
datascene-cli report  PROJECT -o REPORT.html [--cdn] [--tables] [--plot ID ...] [--title TITLE]
datascene-cli pivot   PROJECT --plot ID [-o TABLE.csv]
```

Example: `datascene-cli report Demo\demo.dplot -o report.html --tables`

The CLI exports HTML only. Export PNG, SVG and PDF from the app.

### Keyboard shortcuts

| Keys | Action |
|---|---|
| `Ctrl+N` / `Ctrl+O` / `Ctrl+S` | New / open / save project |
| `Ctrl+T` / `Ctrl+D` / `F2` | New / duplicate / rename plot |
| `Ctrl+Z` / `Ctrl+Y` | Undo / redo |
| `Ctrl+1` / `Ctrl+2` | Tabs / grid layout |
| `Ctrl+L` | Link plots (cross-filter) |
| `Ctrl+Shift+T` | Show or hide the table panel |
| `F5` | Reload all sources |
| `Ctrl+E` / `Ctrl+Shift+E` | Export the plot / export all plots or a report |
| `Ctrl+Shift+C` | Copy the plot as an image |
