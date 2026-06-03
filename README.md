# Duplicate Dependent Views — Revit Add-In

**Vendor:** Brett Hartman — US Army Corps of Engineers

---

## What It Is

A Revit external command add-in that automates the creation of floor plan sets across multiple building levels. It replicates a "source" floor plan — along with all of its cropped dependent views — to any number of target levels in a single operation.

---

## What It Does

1. Scans the active Revit model for all floor plan views that have dependent views attached to them.
2. Presents a dialog where the user:
   - Selects a **source view** (the floor plan to use as a template).
   - Checks one or more **target levels** to copy the view set to.
3. For each selected target level it:
   - Creates a new overall floor plan view on that level, applying the same view template as the source.
   - Renames it by substituting the source level name with the target level name.
   - Duplicates every dependent view from the source and renames each one the same way.
   - Matches the crop box of each new view to its source counterpart — supporting both standard rectangular crops and custom-sketched crop shapes. Custom shapes are translated vertically by the elevation difference between the two levels so they align correctly.
4. All changes are wrapped in a single Revit transaction so the operation is fully undoable.

---

## How It Was Built

| Component | Details |
|---|---|
| Language | C# |
| Target Framework | .NET 8.0 (Windows) |
| UI Framework | Windows Forms (`System.Windows.Forms`) |
| Revit API | `RevitAPI.dll` / `RevitAPIUI.dll` — Revit 2025 |
| Project type | Class library (`.dll`) deployed as a Revit external command |

The project references the Revit 2025 API assemblies directly from `C:\Program Files\Autodesk\Revit 2025\` and marks them as `Private=False` so they are not copied to the output folder (Revit provides them at runtime).

The `.addin` manifest (`DuplicateDependentViews.addin`) registers the command with Revit, pointing to `AlignViewportCommand.DuplicateDependentViewsCommand` inside `DuplicateDependentViews.dll`.

---

## How It Works

### Entry Point
`DuplicateDependentViewsCommand.Execute()` is called by Revit when the user runs the command from the Add-Ins tab.

### Step-by-Step Logic

```
Execute()
│
├── 1. Collect source views
│       FilteredElementCollector → ViewPlan
│       Filter: FloorPlan type, not a template, no parent (primary) view, has dependent views
│
├── 2. Collect all levels
│       FilteredElementCollector → Level, sorted by elevation
│
├── 3. Show Windows Forms dialog
│       ComboBox  → pick source view
│       CheckedListBox → pick one or more target levels
│
├── 4. For each target level (inside one Transaction)
│   │
│   ├── ViewPlan.Create()          → new overall view on target level
│   ├── Apply ViewTemplate         → same template as source
│   ├── Rename                     → swap source level name for target level name
│   ├── doc.Regenerate()           → flush model so crop boundaries exist
│   ├── MatchCropBox()             → copy crop region to new overall view
│   │
│   └── For each dependent view of the source
│       ├── newOverallView.Duplicate(AsDependent) → new dependent view
│       ├── Rename
│       ├── doc.Regenerate()
│       └── MatchCropBox()         → copy crop region to new dependent view
│
└── t.Commit()
```

### Key Helper Methods

**`MatchCropBox(sourceView, targetView)`**  
Copies the crop region from the source to the target. If the source has a custom (non-rectangular) crop shape it uses `ViewCropRegionShapeManager.GetCropShape()` / `SetCropShape()` with a Z-axis translation to account for the level elevation difference. Falls back to a direct `CropBox` assignment if the curve transfer fails.

**`GetSafeViewName(doc, desiredName)`**  
Checks whether a view with the desired name already exists and appends `(1)`, `(2)`, etc. until a unique name is found, preventing Revit from throwing a duplicate-name exception.

---

## Deployment

1. Build the project in Visual Studio (Release or Debug).
2. Copy `DuplicateDependentViews.dll` to a location Revit can reach.
3. Copy `DuplicateDependentViews.addin` to one of Revit's add-in folders:
   - All users: `C:\ProgramData\Autodesk\Revit\Addins\2025\`
   - Current user: `%APPDATA%\Autodesk\Revit\Addins\2025\`
4. Update the `<Assembly>` path in the `.addin` file if the DLL is not in the same folder.
5. Launch Revit 2025 — the command appears in the **Add-Ins** tab.
