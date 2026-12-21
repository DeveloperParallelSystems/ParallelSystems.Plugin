using System;
using System.Collections.Generic;

namespace ParallelSystemsPlugin.AssemblyDuplication
{
    // Created by Jhay: safe assembly-token replacement for documentation names.
    public static class AssemblyNameSubstitution
    {
        public static AssemblyNameSubstitutionResult ReplaceExactToken(
            string documentName,
            string sourceAssemblyName,
            string proposedAssemblyName)
        {
            if (documentName == null)
                throw new ArgumentNullException(nameof(documentName));
            if (string.IsNullOrEmpty(sourceAssemblyName))
                throw new ArgumentException("Source assembly name is required.", nameof(sourceAssemblyName));
            if (proposedAssemblyName == null)
                throw new ArgumentNullException(nameof(proposedAssemblyName));

            var matches = new List<int>();
            int searchStart = 0;
            while (searchStart <= documentName.Length - sourceAssemblyName.Length)
            {
                int match = documentName.IndexOf(
                    sourceAssemblyName,
                    searchStart,
                    StringComparison.OrdinalIgnoreCase);
                if (match < 0)
                    break;

                int matchEnd = match + sourceAssemblyName.Length;
                bool startsAtBoundary = match == 0 ||
                                        !char.IsLetterOrDigit(documentName[match - 1]);
                bool endsAtBoundary = matchEnd == documentName.Length ||
                                      !char.IsLetterOrDigit(documentName[matchEnd]);

                if (startsAtBoundary && endsAtBoundary)
                    matches.Add(match);

                searchStart = match + sourceAssemblyName.Length;
            }

            if (matches.Count == 0)
                return new AssemblyNameSubstitutionResult(documentName, false, false);
            if (matches.Count > 1)
                return new AssemblyNameSubstitutionResult(documentName, false, true);

            int first = matches[0];

            string value = documentName.Substring(0, first) +
                           proposedAssemblyName +
                           documentName.Substring(first + sourceAssemblyName.Length);

            return new AssemblyNameSubstitutionResult(value, true, false);
        }

        public static AssemblyNameReplacementResult ApplyOutsideFinalNumber(
            string baseTargetName,
            AssemblyNameReplacementRule rule)
        {
            if (string.IsNullOrWhiteSpace(baseTargetName))
                throw new ArgumentException("Base target assembly name is required.", nameof(baseTargetName));
            if (rule == null || !rule.Enabled)
                return new AssemblyNameReplacementResult(baseTargetName, 0, false);

            if (!AssemblyNameParser.TryParse(baseTargetName, out AssemblyNameParts parts, out string error))
                throw new InvalidOperationException("No generated numeric block in target name '" + baseTargetName + "': " + error);

            int prefixMatches = CountOccurrences(parts.Prefix, rule.Find);
            int suffixMatches = CountOccurrences(parts.Suffix, rule.Find);
            string newPrefix = ReplaceOrdinal(parts.Prefix, rule.Find, rule.ReplaceWith);
            string newSuffix = ReplaceOrdinal(parts.Suffix, rule.Find, rule.ReplaceWith);
            string finalTarget = newPrefix + parts.NumericText + newSuffix;

            if (!AssemblyNameParser.TryParse(finalTarget, out AssemblyNameParts reparsed, out string reparseError) ||
                !string.Equals(reparsed.NumericText, parts.NumericText, StringComparison.Ordinal) ||
                !string.Equals(reparsed.Prefix, newPrefix, StringComparison.Ordinal) ||
                !string.Equals(reparsed.Suffix, newSuffix, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Replacement would merge or change the final numeric block: '" + finalTarget +
                    "'. Keep a separator before the group number." +
                    (string.IsNullOrEmpty(reparseError) ? string.Empty : " (" + reparseError + ")"));
            }

            if (string.IsNullOrWhiteSpace(finalTarget))
                throw new InvalidOperationException("Replacement produced an empty target name.");
            if (!string.Equals(finalTarget, finalTarget.Trim(), StringComparison.Ordinal))
                throw new InvalidOperationException("The new assembly name cannot start or end with whitespace: '" + finalTarget + "'.");

            return new AssemblyNameReplacementResult(
                finalTarget,
                prefixMatches + suffixMatches,
                !string.Equals(finalTarget, baseTargetName, StringComparison.Ordinal));
        }

        private static int CountOccurrences(string source, string find)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(find))
                return 0;

            int count = 0;
            int index = 0;
            while ((index = source.IndexOf(find, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += find.Length;
            }
            return count;
        }

        private static string ReplaceOrdinal(string source, string find, string replacement)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(find))
                return source ?? string.Empty;

            return source.Replace(find, replacement ?? string.Empty);
        }
    }

    public sealed class AssemblyNameReplacementRule
    {
        private AssemblyNameReplacementRule(bool enabled, string find, string replaceWith)
        {
            Enabled = enabled;
            Find = find;
            ReplaceWith = replaceWith;
        }

        public bool Enabled { get; }
        public string Find { get; }
        public string ReplaceWith { get; }

        public static AssemblyNameReplacementRule ValidateAndCreate(string findText, string replaceText)
        {
            string find = findText ?? string.Empty;
            string replace = replaceText ?? string.Empty;

            if (HasControlCharacters(find))
                throw new ArgumentException("Find text cannot contain line breaks, tabs, or control characters.");
            if (HasControlCharacters(replace))
                throw new ArgumentException("Replace with cannot contain line breaks, tabs, or control characters.");
            if (find.Length == 0 && replace.Length > 0)
                throw new ArgumentException("Enter Find text, or clear both replacement fields to disable renaming.");
            if (find.Length > 0 && string.IsNullOrWhiteSpace(find))
                throw new ArgumentException("Find text must contain non-blank text.");
            if (find.Length > 0 && string.Equals(find, replace, StringComparison.Ordinal))
                throw new ArgumentException("Find text and Replace with are identical. Clear both to disable renaming.");

            return new AssemblyNameReplacementRule(find.Length > 0, find, replace);
        }

        private static bool HasControlCharacters(string value)
        {
            foreach (char ch in value)
            {
                if (ch < 32 || ch == 127)
                    return true;
            }
            return false;
        }
    }

    public sealed class AssemblyNameReplacementResult
    {
        public AssemblyNameReplacementResult(string targetName, int replacementMatches, bool textChanged)
        {
            TargetName = targetName;
            ReplacementMatches = replacementMatches;
            TextChanged = textChanged;
        }

        public string TargetName { get; }
        public int ReplacementMatches { get; }
        public bool TextChanged { get; }
    }

    public sealed class AssemblyNameSubstitutionResult
    {
        public AssemblyNameSubstitutionResult(
            string value,
            bool wasReplaced,
            bool isAmbiguous)
        {
            Value = value;
            WasReplaced = wasReplaced;
            IsAmbiguous = isAmbiguous;
        }

        public string Value { get; }

        public bool WasReplaced { get; }

        public bool IsAmbiguous { get; }
    }
}
