namespace MCProHistoryMigration.Extraction.Models;

/// <summary>
/// Canonical enumeration of all migratable source entities.
///
/// This is the single place that maps each entity to its Aggregator API path segment.
/// When a new entity is onboarded:
///   1. Add a value here.
///   2. Add its path entry in <see cref="SourceEntityPaths.Map"/>.
///   3. Create models, mapper, and an ApiBasedExtractor subclass — that's it.
///   No hardcoded strings live in individual extractors.
/// </summary>
public enum SourceEntity
{
    Person,
    Event,
    EventRegistration,
    EventRoleAssignment,
    Membership,
    Order,
    Invoice,
    Payment,
    Product,
    Article,
    Donation,
    Committee,
    CommitteeMembership,
    Session,
    SessionActivity,
    Course,
    Engagement,
    Client,
    GLAccount,
}

/// <summary>
/// Centralised mapping from <see cref="SourceEntity"/> to the API path segment used
/// in every <c>/v1/{entity}</c> call.  One entry per enum value — no string literals
/// anywhere else in the codebase.
/// </summary>
public static class SourceEntityPaths
{
    public static readonly IReadOnlyDictionary<SourceEntity, string> Map =
        new Dictionary<SourceEntity, string>
        {
            [SourceEntity.Person]               = "person",
            [SourceEntity.Event]                = "event",
            [SourceEntity.EventRegistration]    = "event-registration",
            [SourceEntity.EventRoleAssignment]  = "eventroleassignment",
            [SourceEntity.Membership]           = "membership",
            [SourceEntity.Order]                = "order",
            [SourceEntity.Invoice]              = "invoice",
            [SourceEntity.Payment]              = "payment",
            [SourceEntity.Product]              = "product",
            [SourceEntity.Article]              = "article",
            [SourceEntity.Donation]             = "donation",
            [SourceEntity.Committee]            = "committee",
            [SourceEntity.CommitteeMembership]  = "committeemembership",
            [SourceEntity.Session]              = "session",
            [SourceEntity.SessionActivity]      = "sessionactivity",
            [SourceEntity.Course]               = "course",
            [SourceEntity.Engagement]           = "engagement",
            [SourceEntity.Client]               = "client",
            [SourceEntity.GLAccount]            = "glaccount",
        };

    /// <summary>Returns the API path segment for <paramref name="entity"/>.</summary>
    /// <exception cref="InvalidOperationException">Thrown when the entity has no registered path.</exception>
    public static string GetPath(SourceEntity entity) =>
        Map.TryGetValue(entity, out var path)
            ? path
            : throw new InvalidOperationException(
                $"No API path registered for entity '{entity}'. Add it to SourceEntityPaths.Map.");
}
