using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ParallelSystemsPlugin.AutoSheet
{
    internal enum AutoSheetOperation
    {
        Layout,
        LayoutWithoutScaling,
        FixViewNamesAndMarkerVisibility
    }

    internal sealed class AutoSheetLayoutItemResult
    {
        internal ElementId Id { get; set; }
        internal string SheetNumber { get; set; }
        internal string Message { get; set; }
        internal string Details { get; set; }
        internal bool Succeeded { get; set; }
        internal bool MustStop { get; set; }
    }

    internal sealed class AutoSheetLayoutBatchHandler : IExternalEventHandler
    {
        private readonly object _sync = new object();
        private BatchRequest _request;

        internal event Action<Document, AutoSheetLayoutItemResult> ItemProcessed;
        internal event Action<int, int, int> Completed;

        internal bool TryQueue(Document document, IList<(ElementId Id, string SheetNumber)> sheets,
            AutoSheetOperation operation, int? requestedScale, bool stopOnError)
        {
            lock (_sync)
            {
                if (_request != null) return false;
                _request = new BatchRequest(document, sheets.ToList(), operation, requestedScale, stopOnError);
                return true;
            }
        }

        internal void CancelPending()
        {
            lock (_sync)
                _request = null;
        }

        public void Execute(UIApplication application)
        {
            BatchRequest request;
            lock (_sync)
            {
                request = _request;
                _request = null;
            }
            if (request == null) return;

            int succeeded = 0;
            int errors = 0;
            int remaining = request.Sheets.Count;
            try
            {
                Document activeDocument = application.ActiveUIDocument?.Document;
                string startError = GetStartError(activeDocument, request.Document);
                if (startError != null)
                {
                    errors++;
                    ItemProcessed?.Invoke(request.Document, new AutoSheetLayoutItemResult { Message = startError });
                    return;
                }

#if REVIT2024_OR_GREATER
                foreach (var target in request.Sheets)
                {
                    var item = ProcessSheet(request, target.Id, target.SheetNumber);
                    remaining--;
                    if (item.Succeeded) succeeded++;
                    else errors++;

                    ItemProcessed?.Invoke(request.Document, item);
                    if (item.MustStop || (request.StopOnError && !item.Succeeded)) break;
                }
#endif
            }
            finally
            {
                Completed?.Invoke(succeeded, errors, remaining);
            }
        }

        private static string GetStartError(Document activeDocument, Document requestedDocument)
        {
            if (activeDocument == null || !requestedDocument.IsValidObject || !activeDocument.Equals(requestedDocument))
                return "The active project changed before the batch could run.";
            if (!App.IsUserAuthorized)
                return "Access denied. Authorization is required to use AutoSheets Layout.";
#if REVIT2024_OR_GREATER
            return null;
#else
            return "AutoSheets Layout requires Revit 2024 or later.";
#endif
        }

#if REVIT2024_OR_GREATER
        private static AutoSheetLayoutItemResult ProcessSheet(BatchRequest request, ElementId id, string sheetNumber)
        {
            var item = new AutoSheetLayoutItemResult { Id = id, SheetNumber = sheetNumber };
            try
            {
                var sheet = request.Document.GetElement(id) as ViewSheet;
                if (sheet == null || sheet.IsPlaceholder)
                    throw new InvalidOperationException("The selected sheet is no longer available.");

                item.SheetNumber = sheet.SheetNumber;
                var service = new SheetLayoutService(request.Document);
                switch (request.Operation)
                {
                    case AutoSheetOperation.Layout:
                        var layout = service.Run(sheet, request.RequestedScale);
                        item.Message = layout.RepairedAtCurrentScales
                            ? "Layout could not fit the sheet. View names and marker visibility repaired at the current scales."
                            : $"Laid out at 1:{layout.Scale}.";
                        if (layout.RepairedAtCurrentScales)
                            item.Details = string.Join(Environment.NewLine, layout.Attempts.Distinct());
                        break;
                    case AutoSheetOperation.LayoutWithoutScaling:
                        service.RunWithoutScaling(sheet);
                        item.Message = "Updated markers, crops and titles at the current scales.";
                        break;
                    case AutoSheetOperation.FixViewNamesAndMarkerVisibility:
                        service.FixViewNamesAndMarkerVisibility(sheet);
                        item.Message = "View names and marker visibility fixed.";
                        break;
                    default:
                        throw new InvalidOperationException("Unknown AutoSheets batch operation.");
                }
                item.Succeeded = true;
            }
            catch (Exception error)
            {
                item.Message = "Failed. " + error.Message;
                item.MustStop = error is AutoSheetRollbackException || error is AutoSheetCentralModelUnavailableException
                    || error is Autodesk.Revit.Exceptions.RegenerationFailedException;
            }
            return item;
        }
#endif

        public string GetName() => "Parallel Systems - AutoSheets Layout Batch";

        private sealed class BatchRequest
        {
            internal BatchRequest(Document document, List<(ElementId Id, string SheetNumber)> sheets,
                AutoSheetOperation operation, int? requestedScale, bool stopOnError)
            {
                Document = document;
                Sheets = sheets;
                Operation = operation;
                RequestedScale = requestedScale;
                StopOnError = stopOnError;
            }

            internal Document Document { get; }
            internal List<(ElementId Id, string SheetNumber)> Sheets { get; }
            internal AutoSheetOperation Operation { get; }
            internal int? RequestedScale { get; }
            internal bool StopOnError { get; }
        }
    }
}
