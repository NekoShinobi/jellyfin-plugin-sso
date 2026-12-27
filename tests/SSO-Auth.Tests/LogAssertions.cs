using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace SSO_Auth.Tests;

internal static class LogAssertions
{
    public static void Failure(IInvocation entry, string correlation, string type, string? innerType)
    {
        Assert.Equal(LogLevel.Warning, entry.Arguments[0]);
        Assert.Null(entry.Arguments[3]); // A logger can render the entire exception chain.
        var state = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(entry.Arguments[2]);
        var fields = state.ToDictionary();
        Assert.Equal(correlation, fields["Correlation"]);
        Assert.Equal(type, fields["ExceptionType"]);
        Assert.Equal(innerType, fields["InnerExceptionType"]);
        Assert.DoesNotContain("synthetic-", state.ToString());
        Assert.All(fields.Values, value => Assert.DoesNotContain("synthetic-", value?.ToString()));
    }
}
