using System;
using Autodesk.Revit.DB;

namespace ParallelSystemsPlugin.AssemblyDuplication
{
    internal static class AssemblyIdentityFailureHandling
    {
        public static void Configure(Transaction transaction)
        {
            Configure(transaction, null);
        }

        public static void Configure(Transaction transaction, Action<string> onError)
        {
            FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(new RollBackOnErrorPreprocessor(onError));
            options.SetClearAfterRollback(true);
            transaction.SetFailureHandlingOptions(options);
        }

        private sealed class RollBackOnErrorPreprocessor : IFailuresPreprocessor
        {
            private readonly Action<string> _onError;

            public RollBackOnErrorPreprocessor(Action<string> onError)
            {
                _onError = onError;
            }

            public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
            {
                bool hasError = false;
                foreach (FailureMessageAccessor failure in failuresAccessor.GetFailureMessages())
                {
                    if (failure.GetSeverity() == FailureSeverity.Warning)
                    {
                        failuresAccessor.DeleteWarning(failure);
                    }
                    else
                    {
                        hasError = true;
                        _onError?.Invoke(failure.GetSeverity() + ": " + failure.GetDescriptionText());
                    }
                }

                return hasError
                    ? FailureProcessingResult.ProceedWithRollBack
                    : FailureProcessingResult.Continue;
            }
        }
    }
}
