namespace WinGuiMcp.Common;

public sealed class ToolException : Exception
{
    public ToolError Error { get; }

    public ToolException(ToolError error) : base(error.Message)
    {
        Error = error;
    }

    public ToolException(string code, string message, Dictionary<string, object?>? details = null)
        : this(ToolError.Create(code, message, details))
    {
    }

    /// <summary>
    /// The same error for a call that had already acted when it failed: <c>outcomeUnknown</c> keeps scenarios from repeating it.
    /// </summary>
    /// <param name="sentCount">How many characters or key presses were sent, when known.</param>
    public ToolException AfterActing(int? sentCount = null)
    {
        var details = new Dictionary<string, object?>(Error.Details ?? []) { ["outcomeUnknown"] = true };
        if (sentCount is not null)
            details["sentCount"] = sentCount;
        return new ToolException(Error.Code, Error.Message, details);
    }
}
