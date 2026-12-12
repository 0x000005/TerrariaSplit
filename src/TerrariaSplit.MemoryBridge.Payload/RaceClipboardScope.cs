using System;

namespace TerrariaSplit.MemoryBridge.Payload
{
    internal static class RaceClipboardScope
    {
        // Runs synchronously on Terraria's main thread. Leave a newer clipboard value alone.
        internal static void Apply(string template, Func<string> read, Action<string> write, Action paste)
        {
            Apply(template, read, write, paste, delegate { });
        }

        internal static void Apply(string template, Func<string> read, Action<string> write, Action paste, Action validateFormats)
        {
            validateFormats();
            string previous = read() ?? string.Empty;
            bool written = false;
            try
            {
                write(template);
                written = true;
                validateFormats();
                if (!string.Equals(read(), template, StringComparison.Ordinal))
                    throw new InvalidOperationException("The clipboard changed before the Race player template could be pasted.");
                paste();
            }
            finally
            {
                if (written)
                {
                    validateFormats();
                    if (string.Equals(read(), template, StringComparison.Ordinal)) write(previous);
                }
            }
        }

        internal static void RequirePlainTextFormats(string[] formats)
        {
            foreach (string format in formats)
            {
                string normalized = (format ?? string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
                if (normalized == "text/plain" || normalized == "text/plain;charset=utf-8" ||
                    normalized == "utf8_string" || normalized == "text" || normalized == "string" ||
                    normalized == "compound_text" || normalized == "targets" || normalized == "timestamp" ||
                    normalized == "multiple" || normalized == "save_targets") continue;
                throw new InvalidOperationException("The clipboard contains a non-plain-text or unsupported format; the Race template was not allowed to replace it.");
            }
        }
    }
}
