using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Xunit;

public class ContactLogTests
{
    private sealed class Lines : ILogger<ContactSender>
    {
        public List<string> Written { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) =>
            Written.Add(format(state, error));
    }

    [Fact]
    public async Task The_log_notes_a_message_without_keeping_who_wrote_or_what()
    {
        var log = new Lines();
        var sender = new ContactSender(new ConfigurationBuilder().Build(), log);

        await sender.SendAsync(new ContactMessage("Pat Doe", "pat@example.com", "secret plans", DateTimeOffset.UnixEpoch), default);

        var written = Assert.Single(log.Written);
        Assert.DoesNotContain("Pat", written);
        Assert.DoesNotContain("pat@example.com", written);
        Assert.DoesNotContain("secret plans", written);
    }
}
