using System.Text;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// What Rewind logs of an exception. Not its message, nor one of those inside it: a message can quote content, as SQL
/// Server's does when a value doesn't fit.
/// </summary>
internal static class RewindLog
{
    /// <summary>The types of the exception and of those inside it, each with where it was thrown.</summary>
    public static string Describe(Exception exception)
    {
        var text = new StringBuilder();

        void Add(Exception found, string prefix)
        {
            text.AppendLine().Append(prefix).Append(found.GetType().FullName);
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
