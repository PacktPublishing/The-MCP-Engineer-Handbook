// The support-desk server from HelpdeskFlawed after a tool review (see ../../README.md).
// The backend and the data are the same. What changed is the surface a model sees: names,
// descriptions, arguments, results, errors and annotations. The comments say which part of
// the book each decision comes from.

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

var builder = Host.CreateApplicationBuilder(args);

// Stdio servers must not write logs to stdout: it would corrupt the JSON-RPC stream.
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services
    .AddMcpServer(options =>
    {
        // Hosts often prefix tool names with the server name, so keep it short (§2.6.2).
        options.ServerInfo = new() { Name = "helpdesk", Version = "2.0.0" };

        // Many hosts never show instructions to the model, so nothing below depends on
        // them (§5.1.2). Every tool description stands on its own.
        options.ServerInstructions =
            "Support tickets and customers for Acme. Ticket IDs look like tkt_7k2m.";
    })
    .WithStdioServerTransport()
    .WithTools<TicketTools>()
    .WithRequestFilters(filters => filters.AddCallToolFilter(next => async (request, cancellationToken) =>
    {
        // The SDK binds the arguments before the tool method runs. When binding fails (a
        // value outside an enum, a missing required argument, a string where a number
        // belongs), the model gets "An error occurred invoking '<tool>'." and nothing to
        // correct itself with. This filter turns those failures into an error that says
        // the tool did not run and repeats the input schema (§5.1.4, §10.2.5).
        //
        // It relies on the tools throwing McpException for their own errors, so that a
        // JsonException or ArgumentException can only come from binding.
        try
        {
            return await next(request, cancellationToken);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException &&
                                   request.MatchedPrimitive is McpServerTool tool)
        {
            var reason = ex is ArgumentException { ParamName: { } paramName } missing
                ? missing.Message.Replace($" (Parameter '{paramName}')", "")
                : "An argument has the wrong type, or a value that is not one of the allowed ones.";
            return new CallToolResult
            {
                IsError = true,
                Content =
                [
                    new TextContentBlock
                    {
                        Text = $"{tool.ProtocolTool.Name} did not run, because the arguments don't match its input schema. " +
                               $"{reason} The schema is: {tool.ProtocolTool.InputSchema.GetRawText()}",
                    },
                ],
            };
        }
    }));

await builder.Build().RunAsync();

[McpServerToolType]
public class TicketTools
{
    // One search tool where there were two overlapping ones (§2.4). The arguments are flat
    // and each has a description (§2.4), the fixed value sets are enums in the schema
    // (§2.2.1), and the result is a few fields per ticket instead of every field (§5.1.4).
    [McpServerTool(Name = "search_tickets", ReadOnly = true, OpenWorld = false),
     Description(
        "Search support tickets (helpdesk cases) by text, status, priority or assignee. Use it " +
        "to find a ticket when you don't have its ID, or to list tickets, for example every " +
        "open urgent one. Returns one line per ticket, most recently updated first: ticket ID, " +
        "status, priority, assignee, date of last update and title. Call get_ticket with a " +
        "ticket ID for the full text.")]
    public static string SearchTickets(
        [Description("Words to look for in the title and description, e.g. 'invoice VAT'. Omit to list by the other filters.")]
        string? query = null,
        [Description("Only tickets with this status.")] TicketStatus? status = null,
        [Description("Only tickets with this priority.")] TicketPriority? priority = null,
        [Description("Only tickets assigned to this support agent's email address, or 'unassigned' for tickets nobody has taken.")]
        string? assigneeEmail = null,
        [Description("Maximum number of tickets to return, 1 to 50.")] int limit = 10)
    {
        IEnumerable<Ticket> tickets = Store.Tickets;
        foreach (var word in (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            tickets = tickets.Where(t =>
                t.Title.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                t.Body.Contains(word, StringComparison.OrdinalIgnoreCase));
        if (status is { } s) tickets = tickets.Where(t => t.Status == s);
        if (priority is { } p) tickets = tickets.Where(t => t.Priority == p);
        if (assigneeEmail is not null)
            tickets = string.Equals(assigneeEmail, "unassigned", StringComparison.OrdinalIgnoreCase)
                ? tickets.Where(t => t.Assignee is null)
                : tickets.Where(t => string.Equals(t.Assignee, assigneeEmail, StringComparison.OrdinalIgnoreCase));

        var matches = tickets.OrderByDescending(t => t.Updated).ToList();
        if (matches.Count == 0)
            return "No tickets match. Try fewer words in query, or drop a filter.";

        // An out-of-range limit is clamped, not rejected: the model's intent is clear (§5.1.4).
        limit = Math.Clamp(limit, 1, 50);
        var result = new StringBuilder();
        result.AppendLine(matches.Count <= limit
            ? $"{matches.Count} matching ticket(s):"
            : $"Showing {limit} of {matches.Count} matching tickets. Narrow the search or raise limit to see more:");
        foreach (var t in matches.Take(limit))
            result.AppendLine(
                $"{t.Id}  {Wire(t.Status)}  {Wire(t.Priority)}  {t.Assignee ?? "unassigned"}  " +
                $"updated {t.Updated:yyyy-MM-dd}  {t.Title}");
        return result.ToString();
    }

    [McpServerTool(Name = "get_ticket", ReadOnly = true, OpenWorld = false),
     Description(
        "Read one support ticket: title, description, status, priority, assignee, customer and " +
        "due date. Ticket IDs look like tkt_7k2m and come from search_tickets or create_ticket.")]
    public static string GetTicket(
        [Description("The ticket's ID, e.g. tkt_7k2m.")] string ticketId,
        [Description("Set to true to also get the comments, each marked as an internal note or a public reply.")]
        bool includeComments = false)
    {
        var t = Store.Ticket(ticketId);
        var customer = Store.Customer(t.CustomerId);
        var result = new StringBuilder();
        result.AppendLine($"{t.Id}: {t.Title}");
        result.AppendLine($"Status {Wire(t.Status)}, priority {Wire(t.Priority)}, assignee {t.Assignee ?? "unassigned"}");
        result.AppendLine($"Customer: {customer.Name} <{customer.Email}> ({customer.Id})");
        result.AppendLine($"Created {t.Created:yyyy-MM-dd}, updated {t.Updated:yyyy-MM-dd}, due {t.Due?.ToString("yyyy-MM-dd") ?? "not set"}");
        result.AppendLine();
        result.AppendLine(t.Body);
        if (includeComments)
        {
            result.AppendLine();
            foreach (var c in t.Comments)
                result.AppendLine($"[{c.At:yyyy-MM-dd} {c.Author}, {(c.Internal ? "internal note" : "public reply")}] {c.Text}");
        }
        else
        {
            result.AppendLine();
            result.AppendLine($"{t.Comments.Count} comment(s) not shown. Pass includeComments: true to read them.");
        }
        return result.ToString();
    }

    // The result leads with the new ticket's ID. It is the handle every later call needs,
    // and the model can only pass on what it has seen (§2.6.3).
    [McpServerTool(Name = "create_ticket", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false),
     Description(
        "Open a new support ticket for an existing customer. The ticket starts with status " +
        "open and priority normal, and nobody is notified. Returns the new ticket's ID.")]
    public static string CreateTicket(
        [Description("One-line summary of the problem.")] string title,
        [Description("The full problem description, in the customer's words where possible.")] string description,
        [Description("The customer's email address or customer ID (cus_...).")] string customer,
        [Description("Optional due date as YYYY-MM-DD, e.g. 2026-12-15.")] string? dueDate = null)
    {
        var owner = Store.CustomerByEmailOrId(customer);
        DateTime? due = null;
        if (dueDate is not null)
        {
            if (!DateTime.TryParseExact(dueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                throw new McpException(
                    $"dueDate '{dueDate}' is not a date this tool can read. Use YYYY-MM-DD, e.g. 2026-12-15. " +
                    $"Today is {Store.Now:yyyy-MM-dd}.");
            due = parsed;
        }

        var ticket = new Ticket
        {
            Id = Store.NewTicketId(),
            Title = title,
            Body = description,
            CustomerId = owner.Id,
            Due = due,
            Created = Store.Now,
            Updated = Store.Now,
        };
        ticket.Comments.Add(new Comment(Store.Now, "customer", description, false));
        Store.Tickets.Add(ticket);

        // A next-step hint that fits what was just done (§5.1.4). It names tools and
        // nothing else: a result is no place to steer the conversation elsewhere.
        return $"Created ticket {ticket.Id} for {owner.Name} <{owner.Email}>. Status open, priority normal, unassigned. " +
               "Use update_ticket to set priority or assignee, or add_ticket_comment to reply to the customer.";
    }

    // The ticket is an explicit argument. The flawed server kept a "selected ticket" in a
    // static field, which every caller shared and no model could see (§2.6.3, §5.2.1).
    //
    // Destructive stays true: the tool overwrites fields, and the specification reserves
    // false for tools that only add. Hosts treat annotations as hints, and the honest hint
    // is the useful one (§5.2.3).
    [McpServerTool(Name = "update_ticket", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false),
     Description(
        "Change a support ticket's status, priority or assignee. Pass only the fields to " +
        "change; the rest stay as they are. The customer is not notified of any change: to " +
        "tell them, use add_ticket_comment with visibility public. Returns the ticket's new state.")]
    public static string UpdateTicket(
        [Description("The ticket's ID, e.g. tkt_7k2m.")] string ticketId,
        [Description("New status.")] TicketStatus? status = null,
        [Description("New priority.")] TicketPriority? priority = null,
        [Description("Email address of the support agent to assign the ticket to, or 'unassigned' to clear the assignee.")]
        string? assigneeEmail = null)
    {
        var t = Store.Ticket(ticketId);
        if (status is null && priority is null && assigneeEmail is null)
            throw new McpException("Nothing to change. Pass at least one of status, priority or assigneeEmail.");

        if (assigneeEmail is not null)
        {
            if (string.Equals(assigneeEmail, "unassigned", StringComparison.OrdinalIgnoreCase))
                t.Assignee = null;
            else if (Store.Agents.FirstOrDefault(a => string.Equals(a, assigneeEmail, StringComparison.OrdinalIgnoreCase)) is { } agent)
                t.Assignee = agent;
            else
                throw new McpException(
                    $"'{assigneeEmail}' is not a support agent. The agents are: {string.Join(", ", Store.Agents)}. " +
                    "Nothing was changed.");
        }
        if (status is { } s) t.Status = s;
        if (priority is { } p) t.Priority = p;
        t.Updated = Store.Now;
        return $"Updated {t.Id}: status {Wire(t.Status)}, priority {Wire(t.Priority)}, assignee {t.Assignee ?? "unassigned"}.";
    }

    // The flawed tool had an `internal` flag that defaulted to false, so a note-to-self went
    // to the customer by email. Here the model must choose, and the description says what
    // each choice does (§5.1.4, communicating side effects). OpenWorld is true because a
    // public reply leaves the system.
    [McpServerTool(Name = "add_ticket_comment", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true),
     Description(
        "Add a comment to a support ticket. The visibility argument decides who sees it: " +
        "'internal' is a private note for support agents only; 'public' is a reply that is " +
        "emailed to the customer at once and can't be recalled. Returns what was added and, " +
        "for a public reply, the address it was sent to.")]
    public static string AddTicketComment(
        [Description("The ticket's ID, e.g. tkt_7k2m.")] string ticketId,
        [Description("The comment text. A public reply is sent to the customer exactly as written.")] string text,
        [Description("'internal' for a private note, 'public' to email the customer.")] CommentVisibility visibility)
    {
        var t = Store.Ticket(ticketId);
        if (string.IsNullOrWhiteSpace(text))
            throw new McpException("text is empty. Nothing was added or sent.");

        t.Comments.Add(new Comment(Store.Now, "agent", text, visibility == CommentVisibility.Internal));
        t.Updated = Store.Now;
        if (visibility == CommentVisibility.Internal)
            return $"Added an internal note to {t.Id}. The customer can't see it.";

        var customer = Store.Customer(t.CustomerId);
        Store.Outbox.Add((customer.Email, text));
        return $"Added a public reply to {t.Id} and emailed it to {customer.Email}.";
    }

    // One argument that takes either identifier, where the flawed tool had two optional
    // ones and an unstated rule that exactly one be set (§2.2.1, §5.1.4). The result leaves
    // out the billing address and the CRM notes: nothing here needs them (§5.1.4).
    [McpServerTool(Name = "get_customer", ReadOnly = true, OpenWorld = false),
     Description(
        "Look up a customer by email address or customer ID. Returns their name, email, " +
        "customer ID, plan and the IDs of their tickets that are not closed.")]
    public static string GetCustomer(
        [Description("The customer's email address or customer ID (cus_...).")] string customer)
    {
        var c = Store.CustomerByEmailOrId(customer);
        var active = Store.Tickets.Where(t => t.CustomerId == c.Id && t.Status != TicketStatus.Closed).Select(t => t.Id).ToList();
        return $"{c.Name} <{c.Email}> ({c.Id}), {c.Plan} plan. " +
               (active.Count == 0 ? "No tickets that are not closed." : $"Tickets not closed: {string.Join(", ", active)}.");
    }

    // Preview before execute (§5.1.4). The flawed `cleanup` deleted on the first call, under
    // a name that hid it and a read-only annotation that was false.
    [McpServerTool(Name = "preview_ticket_purge", ReadOnly = true, OpenWorld = false),
     Description(
        "Preview permanently deleting old closed tickets. Lists the tickets whose status is " +
        "closed and that were last updated more than closedForDays days ago, and returns a " +
        "preview token. Nothing is deleted by this call. To delete exactly the listed " +
        "tickets, pass the token to purge_closed_tickets.")]
    public static string PreviewTicketPurge(
        [Description("Only tickets closed for more than this many days are included. At least 30.")] int closedForDays = 90)
    {
        if (closedForDays < 30)
            throw new McpException(
                $"closedForDays is {closedForDays}, and the minimum is 30: tickets closed more recently are kept for reopening.");

        var cutoff = Store.Now.AddDays(-closedForDays);
        var doomed = Store.Tickets.Where(t => t.Status == TicketStatus.Closed && t.Updated < cutoff).ToList();
        if (doomed.Count == 0)
            return $"No closed tickets are older than {closedForDays} days. There is nothing to purge.";

        var token = Previews.Add(doomed);
        var result = new StringBuilder();
        result.AppendLine($"{doomed.Count} closed ticket(s) would be permanently deleted:");
        foreach (var t in doomed)
            result.AppendLine($"{t.Id}  closed, last updated {t.Updated:yyyy-MM-dd}  {t.Title}");
        result.AppendLine($"Preview token: {token} (valid for {Previews.TimeToLive.TotalMinutes:0} minutes, usable once).");
        result.Append("Show this list to the user before calling purge_closed_tickets with the token.");
        return result.ToString();
    }

    [McpServerTool(Name = "purge_closed_tickets", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description(
        "Permanently delete the closed tickets listed by a preview. This can't be undone. " +
        "Requires the preview token returned by preview_ticket_purge, which lists what will " +
        "be deleted. A token works once and expires after 10 minutes. If any listed ticket " +
        "changed after the preview, nothing is deleted and the error says so.")]
    public static string PurgeClosedTickets(
        [Description("The preview token returned by preview_ticket_purge, e.g. prv_3f9a1c7e.")] string previewToken)
    {
        // The token identifies a stored plan. It doesn't prove that a person approved it:
        // asking the user is the host's job. Behind authentication, also check here that the
        // token was issued to this caller (§5.1.4).
        if (Previews.Redeem(previewToken) is not { } plan)
            throw new McpException(
                $"Preview token '{previewToken}' is unknown, already used or expired. Nothing was deleted. " +
                "Call preview_ticket_purge to get a new list and token.");

        var changed = plan
            .Where(p => Store.Tickets.FirstOrDefault(t => t.Id == p.Id) is not { } t ||
                        t.Status != TicketStatus.Closed || t.Updated != p.Updated)
            .Select(p => p.Id)
            .ToList();
        if (changed.Count > 0)
            throw new McpException(
                $"Nothing was deleted: {string.Join(", ", changed)} changed after the preview. " +
                "Call preview_ticket_purge again to see the current list.");

        Store.Tickets.RemoveAll(t => plan.Any(p => p.Id == t.Id));
        return $"Permanently deleted {plan.Count} ticket(s): {string.Join(", ", plan.Select(p => p.Id))}.";
    }

    private static string Wire<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
}

// Enums put the valid values in the schema, where every model sees them, instead of in the
// server instructions, where most don't (§2.2.1, §5.1.2). The SDK serves an enum as a set
// of strings; JsonStringEnumMemberName sets the spelling on the wire.
public enum TicketStatus
{
    [JsonStringEnumMemberName("open")] Open,
    [JsonStringEnumMemberName("pending")] Pending,
    [JsonStringEnumMemberName("solved")] Solved,
    [JsonStringEnumMemberName("closed")] Closed,
}

public enum TicketPriority
{
    [JsonStringEnumMemberName("low")] Low,
    [JsonStringEnumMemberName("normal")] Normal,
    [JsonStringEnumMemberName("high")] High,
    [JsonStringEnumMemberName("urgent")] Urgent,
}

public enum CommentVisibility
{
    [JsonStringEnumMemberName("internal")] Internal,
    [JsonStringEnumMemberName("public")] Public,
}

public record Comment(DateTime At, string Author, string Text, bool Internal);

public record CustomerRecord(string Id, string Name, string Email, string Plan, string BillingAddress, string CrmNotes);

public class Ticket
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public TicketStatus Status { get; set; } = TicketStatus.Open;
    public TicketPriority Priority { get; set; } = TicketPriority.Normal;
    public string? Assignee { get; set; }
    public string CustomerId { get; init; } = "";
    public DateTime Created { get; init; }
    public DateTime Updated { get; set; }
    public DateTime? Due { get; init; }
    public List<Comment> Comments { get; init; } = [];
}

// Previewed purges, keyed by token: the explicit handle pattern (§2.6.3) applied to
// preview-before-execute. This sample keeps them in process memory. A deployed server
// keeps them in storage that every instance can reach, because the purge call may land on
// a different instance than the preview did (§5.2.1).
public static class Previews
{
    public static readonly TimeSpan TimeToLive = TimeSpan.FromMinutes(10);

    public sealed record PlannedDelete(string Id, DateTime Updated);

    private static readonly ConcurrentDictionary<string, (List<PlannedDelete> Plan, DateTimeOffset ExpiresAt)> Stored = new();

    public static string Add(IEnumerable<Ticket> tickets)
    {
        var token = "prv_" + RandomNumberGenerator.GetHexString(8, lowercase: true);
        Stored[token] = (tickets.Select(t => new PlannedDelete(t.Id, t.Updated)).ToList(), DateTimeOffset.UtcNow + TimeToLive);
        return token;
    }

    // Single use: redeeming removes the token whether or not the purge then succeeds.
    public static List<PlannedDelete>? Redeem(string token) =>
        Stored.TryRemove(token, out var stored) && stored.ExpiresAt >= DateTimeOffset.UtcNow ? stored.Plan : null;
}

// The fixture backend: a fixed clock and a handful of records, so every run gives the same
// answers. A real server would keep this in a database.
//
// IDs are short and carry a prefix that says what they identify. The model has to copy them
// character for character, and a 36-character GUID costs more tokens and more mistakes
// (§2.6.3).
public static class Store
{
    public static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
    public static readonly string[] Agents = ["sam@acme.example", "priya@acme.example"];
    public static readonly List<(string To, string Text)> Outbox = [];

    public static readonly List<CustomerRecord> Customers =
    [
        new("cus_4nq8", "Ingrid Solberg", "ingrid@fjordbikes.example", "Team",
            "Strandgata 12, 5013 Bergen, Norway", "Renewal due in March. Prefers email."),
        new("cus_9d2r", "Tomás Rivera", "tomas@andesroast.example", "Free",
            "Av. Larco 345, Lima, Peru", "Asked about annual pricing twice."),
        new("cus_6w3k", "Mei Tanaka", "mei@kumolabs.example", "Enterprise",
            "2-1-1 Nihonbashi, Tokyo, Japan", "Has a named account manager."),
    ];

    public static readonly List<Ticket> Tickets =
    [
        Seed("tkt_7k2m", "Cannot log in after password reset", TicketStatus.Open, TicketPriority.High,
            "sam@acme.example", 0, 2, 1, "The reset link works, but the new password is rejected on the login page."),
        Seed("tkt_3v9x", "Invoice shows the wrong VAT rate", TicketStatus.Pending, TicketPriority.Normal,
            "priya@acme.example", 0, 9, 3, "Our November invoice applies 25% VAT. We are registered in Norway and expect 0% reverse charge."),
        Seed("tkt_8h4c", "Export to CSV times out", TicketStatus.Open, TicketPriority.Urgent,
            null, 2, 1, 0, "Exporting more than 10,000 rows fails with a timeout after 30 seconds."),
        Seed("tkt_2p6f", "How do I add a team member?", TicketStatus.Solved, TicketPriority.Low,
            "sam@acme.example", 1, 20, 18, "I can't find where to invite a colleague to our workspace."),
        Seed("tkt_5t1n", "Refund for duplicate charge", TicketStatus.Closed, TicketPriority.High,
            "priya@acme.example", 1, 75, 60, "We were charged twice for the October subscription."),
        Seed("tkt_9b7q", "Webhook deliveries delayed", TicketStatus.Closed, TicketPriority.Normal,
            "sam@acme.example", 2, 50, 41, "Webhooks arrive up to ten minutes late since last Tuesday."),
        Seed("tkt_4j8w", "Feature request: dark mode", TicketStatus.Closed, TicketPriority.Low,
            null, 0, 12, 10, "Would love a dark theme for the dashboard."),
    ];

    // Lookups fail with a message that says how to succeed (§5.1.4). They throw McpException
    // because the C# SDK passes its message to the model; the message of any other exception
    // is replaced by "An error occurred invoking '<tool>'.", which a model can't act on.
    public static Ticket Ticket(string id) =>
        Tickets.FirstOrDefault(t => string.Equals(t.Id, id.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? throw new McpException(
            $"No ticket has the ID '{id}'. Ticket IDs look like tkt_7k2m. Use search_tickets to find the right one.");

    public static CustomerRecord Customer(string id) => Customers.First(c => c.Id == id);

    public static CustomerRecord CustomerByEmailOrId(string value) =>
        Customers.FirstOrDefault(c =>
            string.Equals(c.Email, value.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Id, value.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? throw new McpException(
            $"No customer matches '{value}'. Pass the customer's full email address or a customer ID such as cus_4nq8.");

    public static string NewTicketId()
    {
        const string alphabet = "23456789bcdfghjkmnpqrstvwxyz"; // no vowels and no look-alike characters
        while (true)
        {
            var id = "tkt_" + RandomNumberGenerator.GetString(alphabet, 4);
            if (Tickets.All(t => t.Id != id)) return id;
        }
    }

    private static Ticket Seed(string id, string title, TicketStatus status, TicketPriority priority, string? assignee,
        int customer, int createdDaysAgo, int updatedDaysAgo, string body) => new()
    {
        Id = id,
        Title = title,
        Body = body,
        Status = status,
        Priority = priority,
        Assignee = assignee,
        CustomerId = Customers[customer].Id,
        Created = Now.AddDays(-createdDaysAgo),
        Updated = Now.AddDays(-updatedDaysAgo),
        Comments =
        [
            new(Now.AddDays(-createdDaysAgo), "customer", body, false),
            new(Now.AddDays(-updatedDaysAgo), "agent", "Thanks for reaching out. We are looking into this.", false),
        ],
    };
}
