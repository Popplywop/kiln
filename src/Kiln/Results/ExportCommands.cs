using System.Text;

using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Data.Export;

namespace Kiln.Results;

/// <summary>Writing a result set to a file, as a command.</summary>
internal static class ExportCommands
{
    /// <summary>
    /// Writes <paramref name="rows"/> to <paramref name="path"/>, streaming. Without <paramref name="overwrite"/> an
    /// existing file is left alone and the reply is <see cref="ExportExistsMsg"/>; otherwise <see cref="ExportDoneMsg"/> or
    /// <see cref="ExportFailedMsg"/>.
    /// </summary>
    public static ICmd ToFile(string path, ExportFormat format, IReadOnlyList<ColumnInfo> columns, IEnumerable<object?[]> rows, bool overwrite) =>
        Cmd.Run(ct => Task.Run(() => Write(path, format, columns, rows, overwrite), ct));

    /// <summary>The write itself, callable from a test: the message the command would reply with.</summary>
    internal static IMsg Write(string path, ExportFormat format, IReadOnlyList<ColumnInfo> columns, IEnumerable<object?[]> rows, bool overwrite)
    {
        string? temp = null;
        try
        {
            var full = Path.GetFullPath(path);
            if (Directory.Exists(full)) return new ExportFailedMsg(full + " is a directory.");
            if (!overwrite && File.Exists(full)) return new ExportExistsMsg(full);

            // Written beside the target and moved into place, so a failure half way leaves no half file,
            // and replacing a file never loses the old one before the new one is whole.
            temp = full + ".kiln-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            ExportSummary summary;
            // No BOM: Excel and every parser read UTF-8, and a BOM is the one thing a JSON parser rejects.
            using (var writer = new StreamWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false)))
                summary = ResultExporter.Write(writer, format, columns, rows);
            // A file that appeared while the rows were written is not overwritten without being asked.
            File.Move(temp, full, overwrite);
            temp = null;
            return new ExportDoneMsg(full, summary.Rows);
        }
        catch (IOException) when (!overwrite && temp is not null && File.Exists(Path.GetFullPath(path)))
        {
            return new ExportExistsMsg(Path.GetFullPath(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new ExportFailedMsg(e.Message);
        }
        finally
        {
            if (temp is not null) { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }
}
