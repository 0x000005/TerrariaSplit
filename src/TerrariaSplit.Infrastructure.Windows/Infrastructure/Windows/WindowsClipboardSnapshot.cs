using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TerrariaSplit.Infrastructure.Windows
{
    // Shared with the .NET Framework game host. Materialize delayed data before replacing the clipboard.
    public sealed class WindowsClipboardSnapshot : IDisposable
    {
        private readonly List<IDisposable> owned = new List<IDisposable>();
        public DataObject Data { get; } = new DataObject();

        public static WindowsClipboardSnapshot Capture(IDataObject source)
        {
            var saved = new WindowsClipboardSnapshot();
            try
            {
                string[] formats = source.GetFormats(false);
                int captured = 0;
                foreach (string format in formats)
                {
                    object value;
                    try
                    {
                        var original = source.GetData(format, false);
                        if (original == null) continue;
                        value = original;
                    }
                    catch (ExternalException) { continue; }
                    object copy = value;
                    if (value is System.Drawing.Image image) copy = image.Clone();
                    else if (value is MemoryStream stream) copy = new MemoryStream(stream.ToArray());
                    else if (value is Array array) copy = array.Clone();
                    if (!ReferenceEquals(copy, value) && copy is IDisposable clone) saved.owned.Add(clone);
                    saved.Data.SetData(format, false, copy);
                    captured++;
                }
                if (formats.Length > 0 && captured == 0)
                    throw new ExternalException("No advertised clipboard format could be backed up.");
                return saved;
            }
            catch { saved.Dispose(); throw; }
        }

        public void Dispose()
        {
            foreach (IDisposable item in owned) item.Dispose();
            owned.Clear();
        }

        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();
    }
}
