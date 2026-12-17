namespace Xians.Lib.Temporal.Workflows.Contacts.Models;

/// <summary>Activity payload for emailing the tenant's contacts.</summary>
public class ContactEmailActivityRequest
{
    public required string Subject { get; set; }
    public required string Body { get; set; }
}
