using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class LabReportAccess(AppDbContext database, RelationshipAccessService access, LabConsentPolicy policy, TimeProvider clock)
{
    private long? _credentialsVersion;
    private Guid? _sessionId;
    internal async Task<ProfileIdentity> Actor(HttpContext context, CancellationToken token, bool ownerOnly = false)
    {
        var actor = await access.RequireAsync(context.User, token, context.Request);
        if (long.TryParse(context.User.FindFirst("credentialsVersion")?.Value, out var version)) _credentialsVersion = version;
        if (WebSessionService.TryIdentity(context.User, out _, out var sessionId, out _)) _sessionId = sessionId;
        if (ownerOnly && (actor.Role != UserRole.Client || actor.AccountRole != UserRole.Client || actor.ClientId is null ||
            context.User.Identity?.AuthenticationType == WebSessionAuthentication.Scheme)) throw new ResourceOperationException(403);
        return actor;
    }

    internal async Task LockOwner(ProfileIdentity actor, CancellationToken token)
    {
        if (actor.Role != UserRole.Client || actor.AccountRole != UserRole.Client || actor.ClientId is null) throw new ResourceOperationException(403);
        await access.LockActorAsync(actor, token); await access.LockClientAsync(actor.ClientId.Value, token);
        if (_credentialsVersion is null || !await database.Users.AnyAsync(x => x.Id == actor.UserId && x.CredentialsVersion == _credentialsVersion, token))
            throw new ResourceOperationException(401);
        if (!await database.ClientProfiles.AnyAsync(x => x.Id == actor.ClientId && x.UserId == actor.UserId, token)) throw new ResourceOperationException(403);
    }
    internal async Task<DietitianClientRelationship> OwnRelationship(ProfileIdentity actor, Guid id, CancellationToken token, bool active = false)
    {
        var row = await database.DietitianClientRelationships.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ClientId == actor.ClientId, token)
            ?? throw new ResourceOperationException(404);
        if (active && row.Status != RelationshipStatus.Active) throw new ResourceOperationException(409);
        return row;
    }
    private IQueryable<ConsentRecord> CurrentConsents()
    {
        // Only the current text grants access. Older texts (including synthetic v1) predate the
        // relationship-wide scope, so they stay as evidence but never open any report.
        var version = policy.Version; var hash = policy.Hash;
        var available = policy.Available;
        return database.ConsentRecords.Where(x => available &&
            x.ConsentType == "lab_report_sharing" && x.Scope == "relationship" && x.Granted && x.WithdrawnAt == null &&
            (x.PolicyVersion == version && x.PolicyTextHash == hash));
    }
    internal IQueryable<ConsentRecord> ValidConsents(Guid relationshipId, Guid userId) =>
        CurrentConsents().Where(x => x.RelationshipId == relationshipId && x.UserId == userId);
    // Same rule as RequireGrant, for every relationship in one query.
    internal IQueryable<Guid> GrantedRelationshipIds()
    {
        var consents = CurrentConsents();
        return database.DataSharingPermissions.Where(x => x.Category == "lab_reports" && x.IsGranted && x.ConsentRecordId != null &&
            consents.Any(c => c.Id == x.ConsentRecordId && c.RelationshipId == x.RelationshipId && database.DietitianClientRelationships.Any(r =>
                r.Id == x.RelationshipId && database.ClientProfiles.Any(p => p.Id == r.ClientId && p.UserId == c.UserId)))).Select(x => x.RelationshipId);
    }
    internal async Task ValidateConsent(Guid id, Guid relationship, Guid user, CancellationToken token, bool current = true)
    {
        if (!current)
        {
            if (!await database.ConsentRecords.AnyAsync(x => x.Id == id && x.UserId == user && x.RelationshipId == relationship &&
                x.ConsentType == "lab_report_sharing" && x.Scope == "relationship", token)) throw new ResourceOperationException(422);
        }
        else if (!await ValidConsents(relationship, user).AnyAsync(x => x.Id == id, token)) throw new ResourceOperationException(422);
    }
    internal async Task RequireGrant(Guid relationship, Guid client, CancellationToken token)
    {
        var user = await database.ClientProfiles.Where(x => x.Id == client).Select(x => x.UserId).SingleAsync(token);
        var consentIds = ValidConsents(relationship, user).Select(x => x.Id);
        if (!await database.DataSharingPermissions.AnyAsync(x => x.RelationshipId == relationship && x.Category == "lab_reports" &&
            x.IsGranted && x.ConsentRecordId != null && consentIds.Contains(x.ConsentRecordId.Value), token)) throw new ResourceOperationException(403);
    }
    internal async Task<Guid> ExpertRelationship(ProfileIdentity actor, Guid client, CancellationToken token)
    {
        if (actor.Role != UserRole.Dietitian || actor.DietitianId is null || !actor.IsDietitianVerified) throw new ResourceOperationException(403);
        if (!await database.DietitianProfiles.AnyAsync(x => x.Id == actor.DietitianId && x.IsVerified && x.User.IsEmailVerified && x.User.Role != UserRole.Admin, token))
            throw new ResourceOperationException(403);
        var relationship = await database.DietitianClientRelationships.Where(x => x.ClientId == client && x.DietitianId == actor.DietitianId &&
            x.Status == RelationshipStatus.Active).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(token) ?? throw new ResourceOperationException(404);
        await RequireGrant(relationship, client, token); return relationship;
    }
    internal async Task<LabReport> Report(ProfileIdentity actor, Guid id, CancellationToken token, bool ownerOnly = false)
    {
        var row = await database.LabReports.AsNoTracking().Include(x => x.Document).SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, token)
            ?? throw new ResourceOperationException(404);
        if (actor.Role == UserRole.Client)
        {
            if (row.ClientId != actor.ClientId) throw new ResourceOperationException(404);
        }
        else
        {
            if (ownerOnly) throw new ResourceOperationException(403);
            var relationship = await ExpertRelationship(actor, row.ClientId, token);
            // One relationship-scoped consent covers every report; the owner may hide a report,
            // and a document that has not passed the scanner is never visible to an expert.
            if (await database.LabReportShares.AnyAsync(x => x.LabReportId == row.Id && x.RelationshipId == relationship && !x.IsGranted, token) ||
                row.Document is { Status: not "clean" }) throw new ResourceOperationException(403);
        }
        return row;
    }
    internal async Task<LabReport> LockReport(ProfileIdentity actor, Guid id, CancellationToken token)
    {
        await LockOwner(actor, token);
        var row = await database.LabReports.FromSqlInterpolated($"SELECT * FROM lab_reports WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(token);
        if (row is null || row.ClientId != actor.ClientId || row.DeletedAt != null) throw new ResourceOperationException(404);
        return row;
    }

    internal async Task<LabReport> LockExpertReport(ProfileIdentity actor, Guid id, CancellationToken token)
    {
        var candidate = await Report(actor, id, token);
        await LockExpertClient(actor, candidate.ClientId, token);
        await Report(actor, id, token);
        return await database.LabReports.FromSqlInterpolated($"SELECT * FROM lab_reports WHERE id = {id} FOR UPDATE").SingleAsync(token);
    }

    internal async Task<Guid> LockExpertClient(ProfileIdentity actor, Guid clientId, CancellationToken token)
    {
        await ExpertRelationship(actor, clientId, token);
        if (actor.Role != UserRole.Dietitian || actor.DietitianId is null) throw new ResourceOperationException(403);
        await access.LockActorAsync(actor, token);
        await access.LockClientAsync(clientId, token);
        await database.DietitianProfiles.FromSqlInterpolated($"SELECT * FROM dietitian_profiles WHERE id = {actor.DietitianId.Value} FOR UPDATE").AsNoTracking().SingleAsync(token);
        if (_sessionId is { } sessionId)
        {
            var session = await database.AuthSessions.FromSqlInterpolated($"SELECT * FROM auth_sessions WHERE id = {sessionId} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(token);
            if (session is null || session.UserId != actor.UserId || session.RevokedAt != null || session.IdleExpiresAt <= clock.GetUtcNow() || session.AbsoluteExpiresAt <= clock.GetUtcNow())
                throw new ResourceOperationException(401);
        }
        else if (_credentialsVersion is null || !await database.Users.AnyAsync(x => x.Id == actor.UserId && x.CredentialsVersion == _credentialsVersion, token)) throw new ResourceOperationException(401);
        return await ExpertRelationship(actor, clientId, token);
    }
}
