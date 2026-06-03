using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Forms = System.Windows.Forms;

namespace AlignViewportCommand 
{
    [Transaction(TransactionMode.Manual)]
    public class DuplicateDependentViewsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;

            // 1. Find all valid "Source" views (Floor plans that have dependent views)
            List<ViewPlan> sourceViews = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>()
                .Where(v => v.ViewType == ViewType.FloorPlan && 
                            !v.IsTemplate && 
                            v.GetPrimaryViewId() == ElementId.InvalidElementId && 
                            v.GetDependentViewIds().Count > 0)
                .OrderBy(v => v.Name)
                .ToList();

            if (sourceViews.Count == 0)
            {
                TaskDialog.Show("No Views Found", "There are no floor plans with dependent views in this model to use as a template.");
                return Result.Failed;
            }

            // 2. Find all Levels in the project
            List<Level> allLevels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            // 3. Build the UI Form
            using (Forms.Form prompt = new Forms.Form())
            {
                prompt.Width = 400;
                prompt.Height = 350;
                prompt.FormBorderStyle = Forms.FormBorderStyle.FixedDialog;
                prompt.Text = "Duplicate Dependent Views";
                prompt.StartPosition = Forms.FormStartPosition.CenterScreen;

                Forms.Label lblSource = new Forms.Label() { Left = 20, Top = 20, Width = 350, Text = "1. Select the Source View (Template):" };
                Forms.ComboBox cmbSource = new Forms.ComboBox() { Left = 20, Top = 40, Width = 340, DropDownStyle = Forms.ComboBoxStyle.DropDownList };
                cmbSource.Items.AddRange(sourceViews.Select(v => v.Name).ToArray());
                cmbSource.SelectedIndex = 0;

                Forms.Label lblLevels = new Forms.Label() { Left = 20, Top = 80, Width = 350, Text = "2. Select Target Levels:" };
                
                // FIXED: Added CheckOnClick = true so it only requires a single click
                Forms.CheckedListBox chkLevels = new Forms.CheckedListBox() { Left = 20, Top = 100, Width = 340, Height = 140, CheckOnClick = true };
                chkLevels.Items.AddRange(allLevels.Select(l => l.Name).ToArray());

                Forms.Button btnGenerate = new Forms.Button() { Text = "Generate", Left = 260, Width = 100, Top = 260, DialogResult = Forms.DialogResult.OK };

                prompt.Controls.Add(lblSource);
                prompt.Controls.Add(cmbSource);
                prompt.Controls.Add(lblLevels);
                prompt.Controls.Add(chkLevels);
                prompt.Controls.Add(btnGenerate);
                prompt.AcceptButton = btnGenerate;

                if (prompt.ShowDialog() == Forms.DialogResult.OK)
                {
                    // 4. Gather user selections
                    if (chkLevels.CheckedItems.Count == 0) return Result.Cancelled;
                    
                    ViewPlan selectedSourceView = sourceViews[cmbSource.SelectedIndex];
                    string sourceLevelName = selectedSourceView.GenLevel.Name;

                    List<Level> targetLevels = new List<Level>();
                    foreach (var item in chkLevels.CheckedItems)
                    {
                        targetLevels.Add(allLevels.First(l => l.Name == item.ToString()));
                    }

                    // 5. Execute the generation inside a transaction
                    using (Transaction t = new Transaction(doc, "Duplicate Dependent Views"))
                    {
                        t.Start();

                        foreach (Level targetLevel in targetLevels)
                        {
                            // Skip if the target level is the same as the source level
                            if (targetLevel.Id == selectedSourceView.GenLevel.Id) continue;

                            // Create the new Overall View
                            ViewPlan newOverallView = ViewPlan.Create(doc, selectedSourceView.GetTypeId(), targetLevel.Id);
                            
                            if (selectedSourceView.ViewTemplateId != ElementId.InvalidElementId)
                            {
                                newOverallView.ViewTemplateId = selectedSourceView.ViewTemplateId;
                            }

                            newOverallView.Name = GetSafeViewName(doc, selectedSourceView.Name.Replace(sourceLevelName, targetLevel.Name));
                            
                            // FIXED: Force Revit to update the model immediately so the view boundaries exist
                            doc.Regenerate();
                            
                            // Apply the overall crop if it exists
                            MatchCropBox(selectedSourceView, newOverallView);

                            // Duplicate and match the Dependent Views
                            foreach (ElementId depId in selectedSourceView.GetDependentViewIds())
                            {
                                View sourceDepView = doc.GetElement(depId) as View;
                                
                                ElementId newDepId = newOverallView.Duplicate(ViewDuplicateOption.AsDependent);
                                View newDepView = doc.GetElement(newDepId) as View;

                                newDepView.Name = GetSafeViewName(doc, sourceDepView.Name.Replace(sourceLevelName, targetLevel.Name));

                                // FIXED: Force Revit to update the model again
                                doc.Regenerate();
                                
                                // Apply the dependent crop matching
                                MatchCropBox(sourceDepView, newDepView);
                            }
                        }

                        t.Commit();
                    }
                    return Result.Succeeded;
                }
                return Result.Cancelled;
            }
        }

        // NEW HELPER METHOD: Safely handles both standard and custom-sketched crop regions
        private void MatchCropBox(View sourceView, View targetView)
        {
            // Activate the crop box settings first so we don't throw an error
            targetView.CropBoxActive = sourceView.CropBoxActive;
            targetView.CropBoxVisible = sourceView.CropBoxVisible;

            if (sourceView.CropBoxActive)
            {
                ViewCropRegionShapeManager srcMgr = sourceView.GetCropRegionShapeManager();
                ViewCropRegionShapeManager tgtMgr = targetView.GetCropRegionShapeManager();

                if (srcMgr.ShapeSet)
                {
                    // If the crop box was manually edited (custom shape), we have to translate its coordinates up/down the Z-axis to the new level
                    Level srcLevel = sourceView.GenLevel;
                    Level tgtLevel = targetView.GenLevel;
                    double zOffset = (tgtLevel != null && srcLevel != null) ? tgtLevel.Elevation - srcLevel.Elevation : 0;
                    
                    Transform translation = Transform.CreateTranslation(new XYZ(0, 0, zOffset));
                    IList<CurveLoop> shape = srcMgr.GetCropShape();
                    
                    if (shape.Count > 0)
                    {
                        try
                        {
                            CurveLoop newLoop = CurveLoop.CreateViaTransform(shape[0], translation);
                            tgtMgr.SetCropShape(newLoop);
                        }
                        catch
                        {
                            // Fallback if the custom curve is corrupted
                            targetView.CropBox = sourceView.CropBox;
                        }
                    }
                }
                else
                {
                    // Standard rectangular crop boxes can be copied directly
                    targetView.CropBox = sourceView.CropBox;
                }
            }
        }

        // Helper Method: Prevents Revit from crashing if a view name already exists
        private string GetSafeViewName(Document doc, string desiredName)
        {
            string safeName = desiredName;
            int counter = 1;

            while (new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Any(v => v.Name == safeName))
            {
                safeName = $"{desiredName} ({counter})";
                counter++;
            }
            return safeName;
        }
    }
}