using Microsoft.Extensions.Configuration;
using Xunit;

public class ContactEmailTests
{
    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.ToDictionary(p => p.Key, p => (string?)p.Value)).Build();

    private static readonly ContactMessage Message = new("Pat", "pat@example.com", "Hello\nthere", DateTimeOffset.UnixEpoch);

    [Fact]
    public void The_email_goes_to_the_owner_and_replies_go_to_the_writer()
    {
        var mail = ContactSender.Compose(Message, Config(("Contact:From", "DoNotReply@example.net"), ("Contact:To", "owner@example.com")))!;

        Assert.Equal("DoNotReply@example.net", mail.SenderAddress);
        Assert.Equal("owner@example.com", Assert.Single(mail.Recipients.To).Address);
        Assert.Equal("pat@example.com", Assert.Single(mail.ReplyTo).Address);
        Assert.Equal("11-ol contact: Pat", mail.Content.Subject);
        Assert.Contains("Hello\nthere", mail.Content.PlainText);
    }

    [Fact]
    public void The_email_says_what_the_writer_is_looking_for()
    {
        var m = Message with { Interests = ["AI or platform work (secure AI workspace, automation, integrations)", "Not sure yet, let's talk"] };
        var mail = ContactSender.Compose(m, Config(("Contact:From", "a@example.net"), ("Contact:To", "b@example.com")))!;

        Assert.Contains("Looking for: AI or platform work (secure AI workspace, automation, integrations); Not sure yet, let's talk\n", mail.Content.PlainText);
    }

    [Fact]
    public void The_email_says_when_nothing_was_ticked()
    {
        var mail = ContactSender.Compose(Message, Config(("Contact:From", "a@example.net"), ("Contact:To", "b@example.com")))!;

        Assert.Contains("Looking for: Nothing ticked\n", mail.Content.PlainText);
    }

    [Theory]
    [InlineData("Contact:From")]
    [InlineData("Contact:To")]
    public void Without_a_sender_and_an_owner_address_no_email_is_made(string only) =>
        Assert.Null(ContactSender.Compose(Message, Config((only, "a@example.com"))));
}
