namespace GameInventoryApi.Utils;

public static class VersionComparer
{
    public static bool TryNormalize(string? raw, out string normalized, out int[] parts)
    {
        normalized = string.Empty;
        parts = [];

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim().TrimStart('v', 'V').Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        string[] segments = trimmed.Split('.');
        int[] parsed = new int[segments.Length];

        for (int i = 0; i < segments.Length; i++)
        {
            if (string.IsNullOrEmpty(segments[i]) || !int.TryParse(segments[i], out int val) || val < 0)
            {
                return false;
            }

            parsed[i] = val;
        }

        normalized = trimmed;
        parts = parsed;
        return true;
    }

    public static int Compare(int[] left, int[] right)
    {
        int maxLen = Math.Max(left.Length, right.Length);
        for (int i = 0; i < maxLen; i++)
        {
            int lVal = i < left.Length ? left[i] : 0;
            int rVal = i < right.Length ? right[i] : 0;
            if (lVal != rVal)
            {
                return lVal.CompareTo(rVal);
            }
        }

        return 0;
    }

    public static int Compare(string? left, string? right)
    {
        bool leftOk = TryNormalize(left, out _, out int[] leftParts);
        bool rightOk = TryNormalize(right, out _, out int[] rightParts);

        if (!leftOk && !rightOk) return 0;
        if (!leftOk) return -1;
        if (!rightOk) return 1;

        return Compare(leftParts, rightParts);
    }
}
