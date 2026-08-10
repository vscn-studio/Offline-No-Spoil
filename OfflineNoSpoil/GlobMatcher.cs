using System;
using System.Collections.Generic;

namespace VSCNStudio.OfflineNoSpoil;

internal static class GlobMatcher
{
    internal static bool MatchesAny(string value, IEnumerable<string> patterns)
    {
        foreach (string pattern in patterns)
        {
            if (Matches(value, pattern)) return true;
        }

        return false;
    }

    internal static bool Matches(string value, string pattern)
    {
        int valueIndex = 0;
        int patternIndex = 0;
        int starIndex = -1;
        int retryValueIndex = -1;

        while (valueIndex < value.Length)
        {
            if (patternIndex < pattern.Length &&
                (pattern[patternIndex] == '?' || EqualIgnoreCase(value[valueIndex], pattern[patternIndex])))
            {
                valueIndex++;
                patternIndex++;
                continue;
            }

            if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex++;
                retryValueIndex = valueIndex;
                continue;
            }

            if (starIndex < 0) return false;
            patternIndex = starIndex + 1;
            valueIndex = ++retryValueIndex;
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*') patternIndex++;
        return patternIndex == pattern.Length;
    }

    private static bool EqualIgnoreCase(char left, char right)
    {
        return char.ToUpperInvariant(left) == char.ToUpperInvariant(right);
    }
}
