using System.Globalization;
using System.Text;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// What Rewind logs of an exception. Not its message, nor one of those inside it: a message can quote content, as SQL
/// Server's does when a value doesn't fit. Its result code and, for SQL Server, the error number say what went wrong.
/// </summary>
internal static class RewindLog
{
    /// <summary>The types of the exception and of those inside it, each with its codes and where it was thrown.</summary>
    public static string Describe(Exception exception)
    {
        var text = new StringBuilder();

        void Add(Exception found, string prefix)
        {
            text.AppendLine().Append(prefix).Append(found.GetType().FullName)
                .Append(" (HResult 0x").Append(found.HResult.ToString("X8", CultureInfo.InvariantCulture));
            // By name, as the add-on takes no dependency on the SQL Server client.
            if (found.GetType().Name == "SqlException"
                && found.GetType().GetProperty("Number")?.GetValue(found) is int number)
            {
                text.Append(", number ").Append(number.ToString(CultureInfo.InvariantCulture));
            }

            text.Append(')');
            if (found.StackTrace is { } trace)
            {
                text.AppendLine().Append(trace);
            }

            IEnumerable<Exception> inside = found is AggregateException many
                ? many.InnerExceptions
                : found.InnerException is { } one ? [one] : [];
            foreach (Exception inner in inside)
            {
                Add(inner, "---> ");
            }
        }

        Add(exception, string.Empty);
        return text.ToString();
    }
}
