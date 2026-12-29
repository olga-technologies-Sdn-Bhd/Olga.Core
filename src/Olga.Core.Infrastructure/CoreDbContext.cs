using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Olga.Core.Application;
using Olga.Core.Domain;
using Contracts = Olga.Core.Contracts;

namespace Olga.Core.Infrastructure;

public sealed class CoreDbContext(DbContextOptions<CoreDbContext> options) : DbContext(options), ICoreStore
{
    private static readonly SemaphoreSlim IdempotencyGate = new(1, 1);
    bool ICoreStore.IsRelational => Database.IsRelational();
    public DbSet<MemberProfile> MemberProfiles => Set<MemberProfile>();
    public DbSet<Community> Communities => Set<Community>();
    public DbSet<AdminPrincipal> AdminPrincipals => Set<AdminPrincipal>();
    public DbSet<AdminCommunityAccess> AdminCommunityAccessRows => Set<AdminCommunityAccess>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<MemberProfileImage> MemberProfileImages => Set<MemberProfileImage>();
    public DbSet<Sector> Sectors => Set<Sector>();
    public DbSet<MemberSector> MemberSectors => Set<MemberSector>();
    public DbSet<SectorQuestionnaire> SectorQuestionnaires => Set<SectorQuestionnaire>();
    public DbSet<ProfileQuestion> ProfileQuestions => Set<ProfileQuestion>();
    public DbSet<SectorQuestionnaireQuestion> SectorQuestionnaireQuestions => Set<SectorQuestionnaireQuestion>();
    public DbSet<MemberQuestionnaireResponse> MemberQuestionnaireResponses => Set<MemberQuestionnaireResponse>();
    public DbSet<MemberQuestionAnswer> MemberQuestionAnswers => Set<MemberQuestionAnswer>();
    public DbSet<MemberAccount> MemberAccounts => Set<MemberAccount>();
    public DbSet<MemberIdentity> MemberIdentities => Set<MemberIdentity>();
    public DbSet<ConsentPolicy> ConsentPolicies => Set<ConsentPolicy>();
    public DbSet<MemberConsent> MemberConsents => Set<MemberConsent>();
    public DbSet<EventRecord> EventRecords => Set<EventRecord>();
    public DbSet<VenuePackage> VenuePackages => Set<VenuePackage>();
    public DbSet<Venue> Venues => Set<Venue>();
    public DbSet<EventMatchingPolicy> EventMatchingPolicies => Set<EventMatchingPolicy>();
    public DbSet<EventRegistration> EventRegistrations => Set<EventRegistration>();
    public DbSet<LiveModeSession> LiveModeSessions => Set<LiveModeSession>();
    public DbSet<EventPresence> EventPresences => Set<EventPresence>();
    public DbSet<ConnectionRequest> SocialConnectionRequests => Set<ConnectionRequest>();
    public DbSet<Connection> SocialConnections => Set<Connection>();
    public DbSet<MemberBlock> MemberBlocks => Set<MemberBlock>();
    public DbSet<Conversation> ChatConversations => Set<Conversation>();
    public DbSet<ConversationParticipant> ConversationParticipants => Set<ConversationParticipant>();
    public DbSet<Message> ChatMessages => Set<Message>();
    public DbSet<MessageReceipt> MessageReceipts => Set<MessageReceipt>();
    public DbSet<FileAsset> FileAssets => Set<FileAsset>();
    public DbSet<FileAssetLink> FileAssetLinks => Set<FileAssetLink>();
    public DbSet<NotificationPreference> Preferences => Set<NotificationPreference>();
    public DbSet<ProfileFieldVisibility> FieldVisibilities => Set<ProfileFieldVisibility>();
    public DbSet<MemberDevice> MemberDevices => Set<MemberDevice>();
    public DbSet<PushToken> PushTokens => Set<PushToken>();
    public DbSet<PrivacyRequest> MemberPrivacyRequests => Set<PrivacyRequest>();
    public DbSet<PrivacyRequestTask> PrivacyRequestTasks => Set<PrivacyRequestTask>();
    public DbSet<SyncChange> Changes => Set<SyncChange>();
    public DbSet<ModerationCase> ModerationCases => Set<ModerationCase>();
    public DbSet<MemberReport> MemberReports => Set<MemberReport>();
    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    IQueryable<MemberProfile> ICoreStore.Profiles => MemberProfiles;
    IQueryable<Community> ICoreStore.Communities => Communities;
    IQueryable<AdminPrincipal> ICoreStore.AdminPrincipals => AdminPrincipals;
    IQueryable<AdminCommunityAccess> ICoreStore.AdminCommunityAccess => AdminCommunityAccessRows;
    IQueryable<AdminEventAccess> ICoreStore.AdminEventAccess => Set<AdminEventAccess>();
    IQueryable<AuditEvent> ICoreStore.AuditEvents => AuditEvents;
    IQueryable<MemberProfileImage> ICoreStore.ProfileImages => MemberProfileImages;
    IQueryable<Sector> ICoreStore.Sectors => Sectors;
    IQueryable<MemberSector> ICoreStore.MemberSectors => MemberSectors;
    IQueryable<SectorQuestionnaire> ICoreStore.SectorQuestionnaires => SectorQuestionnaires;
    IQueryable<ProfileQuestion> ICoreStore.ProfileQuestions => ProfileQuestions;
    IQueryable<SectorQuestionnaireQuestion> ICoreStore.SectorQuestionnaireQuestions => SectorQuestionnaireQuestions;
    IQueryable<MemberQuestionnaireResponse> ICoreStore.QuestionnaireResponses => MemberQuestionnaireResponses;
    IQueryable<MemberQuestionAnswer> ICoreStore.QuestionAnswers => MemberQuestionAnswers;
    IQueryable<MemberAccount> ICoreStore.Accounts => MemberAccounts;
    IQueryable<MemberIdentity> ICoreStore.Identities => MemberIdentities;
    IQueryable<ConsentPolicy> ICoreStore.ConsentPolicies => ConsentPolicies;
    IQueryable<MemberConsent> ICoreStore.Consents => MemberConsents;
    IQueryable<EventRecord> ICoreStore.Events => EventRecords;
    IQueryable<VenuePackage> ICoreStore.VenuePackages => VenuePackages;
    IQueryable<VenueImage> ICoreStore.VenueImages => Set<VenueImage>();
    IQueryable<Venue> ICoreStore.Venues => Venues;
    IQueryable<EventMatchingPolicy> ICoreStore.MatchingPolicies => EventMatchingPolicies;
    IQueryable<EventRegistration> ICoreStore.Registrations => EventRegistrations;
    IQueryable<LivePreference> ICoreStore.LivePreferences => Set<LivePreference>();
    IQueryable<LiveModeSession> ICoreStore.LiveSessions => LiveModeSessions;
    IQueryable<EventPresence> ICoreStore.Presence => EventPresences;
    IQueryable<ConnectionRequest> ICoreStore.ConnectionRequests => SocialConnectionRequests;
    IQueryable<Connection> ICoreStore.Connections => SocialConnections;
    IQueryable<MemberBlock> ICoreStore.Blocks => MemberBlocks;
    IQueryable<Conversation> ICoreStore.Conversations => ChatConversations;
    IQueryable<ConversationParticipant> ICoreStore.ConversationParticipants => ConversationParticipants;
    IQueryable<Message> ICoreStore.Messages => ChatMessages;
    IQueryable<MessageReceipt> ICoreStore.MessageReceipts => MessageReceipts;
    IQueryable<FileAsset> ICoreStore.FileAssets => FileAssets;
    IQueryable<FileAssetLink> ICoreStore.FileAssetLinks => FileAssetLinks;
    IQueryable<NotificationPreference> ICoreStore.NotificationPreferences => Preferences;
    IQueryable<ProfileFieldVisibility> ICoreStore.FieldVisibilities => FieldVisibilities;
    IQueryable<MemberDevice> ICoreStore.Devices => MemberDevices;
    IQueryable<PushToken> ICoreStore.PushTokens => PushTokens;
    IQueryable<PrivacyRequest> ICoreStore.PrivacyRequests => MemberPrivacyRequests;
    IQueryable<PrivacyRequestTask> ICoreStore.PrivacyTasks => PrivacyRequestTasks;
    IQueryable<SyncChange> ICoreStore.SyncChanges => Changes;
    IQueryable<ModerationCase> ICoreStore.ModerationCases => ModerationCases;
    IQueryable<MemberReport> ICoreStore.MemberReports => MemberReports;
    IQueryable<IdempotencyRecord> ICoreStore.IdempotencyRecords => IdempotencyRecords;

    void ICoreStore.Add<T>(T entity) => Set<T>().Add(entity);
    void ICoreStore.Remove<T>(T entity) => Set<T>().Remove(entity);
    Task ICoreStore.SaveAsync(CancellationToken ct)
    {
        if (Database.IsRelational()) ApplyDatabaseSyncResourceTypes();
        return SaveChangesAsync(ct);
    }

    async Task<TimeSpan> ICoreStore.ReservePhoneAttemptAsync(string phoneHash, PhoneAttemptLimit limit, DateTimeOffset now, CancellationToken ct)
    {
        // Serialize only the reservation. Never hold the database lock while calling Twilio.
        async Task<TimeSpan> ReserveAsync()
        {
            var attempts = await IdempotencyRecords
                .Where(x => x.Scope == limit.Scope && x.ActorId == phoneHash)
                .OrderBy(x => x.ExpiresAt).ToListAsync(ct);
            var active = attempts.Where(x => x.ExpiresAt > now).ToArray();
            if (active.Length > 0)
            {
                var next = active[^1].CreatedAt + limit.Cooldown;
                if (active.Length >= limit.Permits && active[^limit.Permits].ExpiresAt > next)
                    next = active[^limit.Permits].ExpiresAt;
                if (next > now) return next - now;
            }

            // Reuse expired slots so storage is bounded by the per-number allowance.
            var slot = attempts.FirstOrDefault(x => x.ExpiresAt <= now);
            if (slot is null)
            {
                slot = new IdempotencyRecord
                {
                    Scope = limit.Scope, ActorId = phoneHash, RequestHash = phoneHash,
                    IdempotencyKey = Guid.NewGuid().ToString("N")
                };
                IdempotencyRecords.Add(slot);
            }
            slot.CreatedAt = now;
            slot.ExpiresAt = now + PhoneAttemptLimit.Window;
            await SaveChangesAsync(ct);
            return TimeSpan.Zero;
        }

        if (Database.IsRelational())
            return await RunLockedWriteAsync($"{limit.Scope}:{phoneHash}", null, ReserveAsync, ct);

        await IdempotencyGate.WaitAsync(ct);
        try { return await ReserveAsync(); }
        finally { IdempotencyGate.Release(); }
    }

    Task<T> ICoreStore.RunEventWriteAsync<T>(string resourceLock, string? replayLock, Func<Task<T>> action, CancellationToken ct) =>
        RunLockedWriteAsync(resourceLock, replayLock, action, ct);

    private async Task<T> RunLockedWriteAsync<T>(string resourceLock, string? replayLock, Func<Task<T>> action, CancellationToken ct)
    {
        if (!Database.IsRelational()) return await action();
        var retry = false;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async _ =>
        {
            if (retry) ChangeTracker.Clear();
            retry = true;
            await using var transaction = await Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            async Task LockAsync(string key)
            {
                await using var command = CreateCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", (NpgsqlTransaction)transaction.GetDbTransaction());
                command.Parameters.AddWithValue("key", NpgsqlDbType.Text, key);
                await command.ExecuteScalarAsync(ct);
            }
            if (replayLock is not null) await LockAsync(replayLock);
            await LockAsync(resourceLock);
            var result = await action();
            await transaction.CommitAsync(ct);
            return result;
        }, ct);
    }

    // ops.sync_change's ck_sync_change_values only accepts the resource types in SyncResourceTypes.Database.
    // Map or skip the rest so the surrounding write isn't rejected; remove once the database accepts them.
    private void ApplyDatabaseSyncResourceTypes()
    {
        foreach (var entry in ChangeTracker.Entries<SyncChange>().Where(x => x.State == EntityState.Added).ToList())
        {
            var mapped = SyncResourceTypes.ForDatabase(entry.Entity.ResourceType);
            if (mapped is null) entry.State = EntityState.Detached;
            else entry.Entity.ResourceType = mapped;
        }
    }

    async Task<IdempotencyClaim> ICoreStore.ClaimIdempotencyAsync(string scope, string actorId, string idempotencyKey, string requestHash, DateTimeOffset now, DateTimeOffset leaseExpiresAt, CancellationToken ct)
    {
        if (!Database.IsRelational())
        {
            await IdempotencyGate.WaitAsync(ct);
            try
            {
                var existing = await IdempotencyRecords.SingleOrDefaultAsync(x => x.Scope == scope && x.ActorId == actorId && x.IdempotencyKey == idempotencyKey, ct);
                if (existing is not null && existing.ExpiresAt <= now) { IdempotencyRecords.Remove(existing); await SaveChangesAsync(ct); existing = null; }
                if (existing is not null) return new(false, existing.RequestHash, existing.StatusCode, existing.ResponseRef, existing.ExpiresAt);
                var created = new IdempotencyRecord { Scope = scope, ActorId = actorId, IdempotencyKey = idempotencyKey, RequestHash = requestHash, StatusCode = null, ExpiresAt = leaseExpiresAt };
                IdempotencyRecords.Add(created);
                await SaveChangesAsync(ct);
                return new(true, requestHash, null, null, leaseExpiresAt);
            }
            finally { IdempotencyGate.Release(); }
        }

        var connection = (NpgsqlConnection)Database.GetDbConnection();
        var close = await OpenIfNeededAsync(ct);
        try
        {
            await using var transaction = await connection.BeginAuditedTransactionAsync(ct);
            await using (var remove = CreateCommand("DELETE FROM ops.idempotency_record WHERE scope = @scope AND actor_id = @actor_id AND idempotency_key = @idempotency_key AND expires_at <= @now", transaction))
            {
                AddVarchar(remove, "scope", scope, 64); AddVarchar(remove, "actor_id", actorId, 64); AddVarchar(remove, "idempotency_key", idempotencyKey, 128); AddTimestamp(remove, "now", now);
                await remove.ExecuteNonQueryAsync(ct);
            }
            var acquired = false;
            await using (var insert = CreateCommand("""
                INSERT INTO ops.idempotency_record(scope, actor_id, idempotency_key, request_hash, status_code, created_at, expires_at)
                VALUES (@scope, @actor_id, @idempotency_key, @request_hash, NULL, @now, @lease_expires_at)
                ON CONFLICT (scope, actor_id, idempotency_key) DO NOTHING
                """, transaction))
            {
                AddVarchar(insert, "scope", scope, 64); AddVarchar(insert, "actor_id", actorId, 64); AddVarchar(insert, "idempotency_key", idempotencyKey, 128); AddChar(insert, "request_hash", requestHash); AddTimestamp(insert, "now", now); AddTimestamp(insert, "lease_expires_at", leaseExpiresAt);
                acquired = await insert.ExecuteNonQueryAsync(ct) == 1;
            }
            await using var select = CreateCommand("SELECT request_hash, status_code, response_ref, expires_at FROM ops.idempotency_record WHERE scope = @scope AND actor_id = @actor_id AND idempotency_key = @idempotency_key", transaction);
            AddVarchar(select, "scope", scope, 64); AddVarchar(select, "actor_id", actorId, 64); AddVarchar(select, "idempotency_key", idempotencyKey, 128);
            await using var reader = await select.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("Idempotency claim was not persisted.");
            var result = new IdempotencyClaim(acquired, reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetInt16(1), reader.IsDBNull(2) ? null : reader.GetString(2), GetInstant(reader, "expires_at"));
            await reader.DisposeAsync();
            await transaction.CommitAsync(ct);
            return result;
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task ICoreStore.CompleteIdempotencyAsync(string scope, string actorId, string idempotencyKey, string requestHash, short statusCode, string? responseRef, DateTimeOffset expiresAt, CancellationToken ct)
    {
        if (!Database.IsRelational())
        {
            var row = await IdempotencyRecords.SingleAsync(x => x.Scope == scope && x.ActorId == actorId && x.IdempotencyKey == idempotencyKey && x.RequestHash == requestHash && x.StatusCode == null, ct);
            row.StatusCode = statusCode; row.ResponseRef = responseRef; row.ExpiresAt = expiresAt; await SaveChangesAsync(ct); return;
        }
        await using var command = CreateCommand("UPDATE ops.idempotency_record SET status_code = @status_code, response_ref = @response_ref, expires_at = @expires_at WHERE scope = @scope AND actor_id = @actor_id AND idempotency_key = @idempotency_key AND request_hash = @request_hash AND status_code IS NULL");
        command.Parameters.Add(new NpgsqlParameter("status_code", NpgsqlDbType.Smallint) { Value = statusCode }); AddNullableVarchar(command, "response_ref", responseRef, 128); AddTimestamp(command, "expires_at", expiresAt); AddVarchar(command, "scope", scope, 64); AddVarchar(command, "actor_id", actorId, 64); AddVarchar(command, "idempotency_key", idempotencyKey, 128); AddChar(command, "request_hash", requestHash);
        var close = await OpenIfNeededAsync(ct);
        try { if (await command.ExecuteAuditedNonQueryAsync(ct) != 1) throw new InvalidOperationException("Idempotency claim is no longer active."); }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task ICoreStore.ReleaseIdempotencyAsync(string scope, string actorId, string idempotencyKey, string requestHash, CancellationToken ct)
    {
        if (!Database.IsRelational())
        {
            var row = await IdempotencyRecords.SingleOrDefaultAsync(x => x.Scope == scope && x.ActorId == actorId && x.IdempotencyKey == idempotencyKey && x.RequestHash == requestHash && x.StatusCode == null, ct);
            if (row is not null) { IdempotencyRecords.Remove(row); await SaveChangesAsync(ct); }
            return;
        }
        await using var command = CreateCommand("DELETE FROM ops.idempotency_record WHERE scope = @scope AND actor_id = @actor_id AND idempotency_key = @idempotency_key AND request_hash = @request_hash AND status_code IS NULL");
        AddVarchar(command, "scope", scope, 64); AddVarchar(command, "actor_id", actorId, 64); AddVarchar(command, "idempotency_key", idempotencyKey, 128); AddChar(command, "request_hash", requestHash);
        var close = await OpenIfNeededAsync(ct); try { await command.ExecuteAuditedNonQueryAsync(ct); } finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task ICoreStore.CreateMemberAsync(NewMemberRegistration member, CancellationToken ct)
    {
        if (!Database.IsRelational())
        {
            if (await MemberProfiles.AnyAsync(x => x.MemberId == member.MemberId, ct)) return;
            // Check every identity before tracking any new rows, as PostgreSQL does atomically.
            foreach (var identity in member.Identities)
                if (await MemberIdentities.AnyAsync(x => x.Provider == identity.Provider && x.ProviderSubjectHash == identity.SubjectHash, ct))
                    throw new DomainException("MEMBER_IDENTITY_ALREADY_REGISTERED", 409);
            MemberAccounts.Add(new MemberAccount { MemberId = member.MemberId, CommunityId = member.CommunityId, Status = "ACTIVE" });
            foreach (var identity in member.Identities)
            {
                MemberIdentities.Add(new MemberIdentity
                {
                    MemberId = member.MemberId,
                    Provider = identity.Provider,
                    ProviderSubjectHash = identity.SubjectHash,
                    ProviderSubjectCiphertext = identity.SubjectCiphertext,
                    DisplayHint = identity.DisplayHint,
                    IsPrimary = identity.IsPrimary,
                    VerifiedAt = identity.IsVerified ? DateTimeOffset.UtcNow : null
                });
            }
            MemberProfiles.Add(new MemberProfile
            {
                MemberId = member.MemberId,
                DisplayName = member.DisplayName,
                Headline = member.Headline,
                Biography = member.ProfessionalSummary,
                Sector = member.RoleCategory,
                Visibility = member.Visibility,
                CompletenessScore = member.CompletenessScore,
                Status = "DRAFT"
            });
            await SaveChangesAsync(ct);
            return;
        }

        var connection = (NpgsqlConnection)Database.GetDbConnection();
        var close = await OpenIfNeededAsync(ct);
        try
        {
            await using var transaction = await connection.BeginAuditedTransactionAsync(ct);
            await using (var audit = CreateCommand("SELECT ops.set_audit_context(@actor_id)", transaction))
            {
                AddVarchar(audit, "actor_id", member.MemberId, 64);
                await audit.ExecuteNonQueryAsync(ct);
            }

            await using var account = CreateCommand("""
                INSERT INTO iam.member(member_id, community_id, status, locale, verified_at)
                VALUES (@member_id, @community_id, 'ACTIVE', @locale,
                        CASE WHEN @has_verified_identity THEN CURRENT_TIMESTAMP ELSE NULL END)
                ON CONFLICT (member_id) DO NOTHING
                """, transaction);
            AddVarchar(account, "member_id", member.MemberId, 64);
            AddVarchar(account, "community_id", member.CommunityId, 64);
            AddVarchar(account, "locale", member.Locale, 16);
            account.Parameters.Add(new NpgsqlParameter("has_verified_identity", NpgsqlDbType.Boolean) { Value = member.Identities.Any(x => x.IsVerified) });
            if (await account.ExecuteNonQueryAsync(ct) == 0)
            {
                await transaction.CommitAsync(ct);
                return;
            }

            foreach (var identity in member.Identities)
            {
                await using var identityCommand = CreateCommand("""
                    INSERT INTO iam.member_identity(member_id, provider, provider_subject_hash, provider_subject_ciphertext, display_hint, is_primary, status, verified_at)
                    VALUES (@member_id, @provider, @subject_hash, @subject_ciphertext, @display_hint, @is_primary, 'ACTIVE',
                            CASE WHEN @is_verified THEN CURRENT_TIMESTAMP ELSE NULL END)
                    """, transaction);
                AddVarchar(identityCommand, "member_id", member.MemberId, 64);
                AddVarchar(identityCommand, "provider", identity.Provider, 32);
                AddChar(identityCommand, "subject_hash", identity.SubjectHash);
                identityCommand.Parameters.Add(new NpgsqlParameter("subject_ciphertext", NpgsqlDbType.Bytea) { Value = identity.SubjectCiphertext });
                AddVarchar(identityCommand, "display_hint", identity.DisplayHint, 80);
                identityCommand.Parameters.Add(new NpgsqlParameter("is_primary", NpgsqlDbType.Boolean) { Value = identity.IsPrimary });
                identityCommand.Parameters.Add(new NpgsqlParameter("is_verified", NpgsqlDbType.Boolean) { Value = identity.IsVerified });
                await identityCommand.ExecuteNonQueryAsync(ct);
            }

            await using var profile = CreateCommand("""
                INSERT INTO core.member_profile(member_id, display_name, headline, professional_summary, role_category, profile_status, visibility, completeness_score)
                VALUES (@member_id, @display_name, @headline, @professional_summary, @role_category, 'DRAFT', @visibility, @completeness_score)
                """, transaction);
            AddVarchar(profile, "member_id", member.MemberId, 64);
            AddVarchar(profile, "display_name", member.DisplayName, 150);
            AddNullableVarchar(profile, "headline", member.Headline, 240);
            AddNullableText(profile, "professional_summary", member.ProfessionalSummary);
            AddNullableVarchar(profile, "role_category", member.RoleCategory, 64);
            AddVarchar(profile, "visibility", member.Visibility, 20);
            profile.Parameters.Add(new NpgsqlParameter("completeness_score", NpgsqlDbType.Numeric) { Value = member.CompletenessScore });
            await profile.ExecuteNonQueryAsync(ct);
            // Work Setup is optional. First intent activation advances this baseline to version 1.
            await using var sci = CreateCommand("""
                INSERT INTO social.sci_member_state(state_id, owner_member_id, projection_status, current_projection_version)
                VALUES ('state_' || md5(@member_id), @member_id, 'READY', 0)
                ON CONFLICT (owner_member_id) DO NOTHING
                """, transaction);
            AddVarchar(sci, "member_id", member.MemberId, 64);
            await sci.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && ex.ConstraintName == "ux_member_identity_provider_subject_hash")
        {
            throw new DomainException("MEMBER_IDENTITY_ALREADY_REGISTERED", 409);
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task ICoreStore.EnsureMemberAsync(string memberId, CancellationToken ct)
    {
        if (!Database.IsRelational())
        {
            // Mirror PostgreSQL: a registered member (identity row, standing in for iam.member) without a
            // profile gets the private draft; an unknown ID fails like fk_member_profile_member_id.
            if (await MemberProfiles.AnyAsync(x => x.MemberId == memberId, ct)) return;
            if (!await MemberIdentities.AnyAsync(x => x.MemberId == memberId, ct)) throw new DomainException("MEMBER_NOT_REGISTERED", 404);
            MemberProfiles.Add(new MemberProfile { MemberId = memberId, Status = "DRAFT", Visibility = "HIDDEN" });
            await SaveChangesAsync(ct);
            return;
        }

        await using var command = CreateCommand("""
            INSERT INTO core.member_profile
                (member_id, display_name, profile_status, visibility, completeness_score, row_version, created_at, updated_at)
            VALUES
                (@member_id, '', 'DRAFT', 'HIDDEN', 0, 1, @created_at, @created_at)
            ON CONFLICT (member_id) DO NOTHING
            """);
        AddVarchar(command, "member_id", memberId, 64);
        AddTimestamp(command, "created_at", DateTimeOffset.UtcNow);
        var close = await OpenIfNeededAsync(ct);
        try { await command.ExecuteAuditedNonQueryAsync(ct); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation && ex.ConstraintName == "fk_member_profile_member_id")
        {
            throw new DomainException("MEMBER_NOT_REGISTERED", 404);
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task ICoreStore.MarkIdentityVerifiedAsync(long identityId, string memberId, CancellationToken ct)
    {
        if (!Database.IsRelational())
        {
            var identity = await MemberIdentities.SingleAsync(x => x.Id == identityId, ct);
            identity.VerifiedAt ??= DateTimeOffset.UtcNow;
            await SaveChangesAsync(ct);
            return;
        }

        var connection = (NpgsqlConnection)Database.GetDbConnection();
        var close = await OpenIfNeededAsync(ct);
        try
        {
            await using var transaction = await connection.BeginAuditedTransactionAsync(ct);
            await using (var audit = CreateCommand("SELECT ops.set_audit_context(@actor_id)", transaction))
            {
                AddVarchar(audit, "actor_id", memberId, 64);
                await audit.ExecuteNonQueryAsync(ct);
            }
            await using (var identity = CreateCommand("""
                UPDATE iam.member_identity
                SET verified_at = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP, row_version = row_version + 1
                WHERE member_identity_id = @identity_id AND verified_at IS NULL
                """, transaction))
            {
                identity.Parameters.Add(new NpgsqlParameter("identity_id", NpgsqlDbType.Bigint) { Value = identityId });
                await identity.ExecuteNonQueryAsync(ct);
            }
            await using (var member = CreateCommand("""
                UPDATE iam.member
                SET verified_at = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP, row_version = row_version + 1
                WHERE member_id = @member_id AND verified_at IS NULL
                """, transaction))
            {
                AddVarchar(member, "member_id", memberId, 64);
                await member.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        finally { if (close) await Database.CloseConnectionAsync(); }

        // Verification above runs outside EF and advances the identity's row version.
        // A social login can save its verified email on this same tracked instance.
        var social = MemberIdentities.Local.FirstOrDefault(x => x.Id == identityId && x.Provider is "APPLE" or "GOOGLE");
        if (social is not null)
        {
            await Entry(social).ReloadAsync(ct);
            if (Entry(social).State == EntityState.Detached || social.MemberId != memberId ||
                social.Status != "ACTIVE" || social.VerifiedAt is null)
                throw new DomainException("IDENTITY_CHANGED", 409);
        }
    }

    async Task<HashSet<string>> ICoreStore.GetPhoneContactConnectionsAsync(string memberId, CancellationToken ct)
    {
        // Older requests have no source flag. A later import or a later meeting
        // must not rewrite how the two members originally connected.
        await using var command = CreateCommand("""
            SELECT DISTINCT c.connection_id
            FROM social.connection c
            JOIN social.connection_request r ON r.connection_request_id=c.accepted_request_id
            JOIN social.contact_link l ON l.owner_member_id=CASE WHEN r.context_id='SCI_INVITATION'
                THEN r.recipient_member_id ELSE r.sender_member_id END AND l.origin_type='IMPORT'
            JOIN social.contact_identifier ci ON ci.contact_record_pk=l.contact_record_pk
                AND ci.identifier_type='PHONE' AND ci.hash_key_version='identity-v1' AND ci.created_at<=r.created_at
            JOIN iam.member_identity mi ON mi.provider='PHONE' AND mi.provider_subject_hash=ci.identifier_hash
                AND mi.status='ACTIVE' AND mi.verified_at<=c.connected_at
                AND mi.member_id=CASE WHEN r.context_id='SCI_INVITATION' THEN r.sender_member_id ELSE r.recipient_member_id END
            WHERE c.status='ACTIVE' AND @member_id IN (c.member_low_id,c.member_high_id)
              AND (r.context_id IS NULL OR r.context_id='SCI_INVITATION')
              AND (l.connection_id=c.connection_id OR l.contact_member_id IS NULL)
              AND l.lifecycle_state<>'REMOVED'
            """, null);
        AddVarchar(command, "member_id", memberId, 64);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var close = await OpenIfNeededAsync(ct);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) ids.Add(reader.GetString(0));
            return ids;
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task<(string ConnectionId, string ConversationId)> ICoreStore.AcceptConnectionRequestAsync(
        string requestId, string recipientId, string connectionId, string conversationId,
        string idempotencyKey, string requestHash, IReadOnlyList<ConnectedContactSeed> contacts, CancellationToken ct)
    {
        var close = await OpenIfNeededAsync(ct);
        try
        {
            await using var transaction = await ((NpgsqlConnection)Database.GetDbConnection()).BeginAuditedTransactionAsync(ct);
            await using var command = CreateCommand("SELECT * FROM social.accept_connection_request(@request_id, @recipient_id, @connection_id, @conversation_id, @idempotency_key, @request_hash, @idempotency_expires_at, @sync_expires_at)", transaction);
            AddVarchar(command, "request_id", requestId, 64); AddVarchar(command, "recipient_id", recipientId, 64);
            AddVarchar(command, "connection_id", connectionId, 64); AddVarchar(command, "conversation_id", conversationId, 64);
            AddVarchar(command, "idempotency_key", idempotencyKey, 128); AddChar(command, "request_hash", requestHash);
            AddTimestamp(command, "idempotency_expires_at", DateTimeOffset.UtcNow.AddHours(24)); AddTimestamp(command, "sync_expires_at", DateTimeOffset.UtcNow.AddDays(30));
            string savedConnectionId, savedConversationId;
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("accept_connection_request returned no result.");
                savedConnectionId = reader.GetString(0);
                savedConversationId = reader.GetString(1);
            }
            // Existing relationships already have their contacts and SCI scoring state.
            await using (var firstConnection = CreateCommand("""
                SELECT EXISTS (SELECT 1 FROM social.connection WHERE connection_id=@connection_id AND accepted_request_id=@request_id)
                """, transaction))
            {
                AddVarchar(firstConnection, "connection_id", savedConnectionId, 64);
                AddVarchar(firstConnection, "request_id", requestId, 64);
                if (await firstConnection.ExecuteScalarAsync(ct) is false)
                {
                    await transaction.CommitAsync(ct);
                    return (savedConnectionId, savedConversationId);
                }
            }
            await using (var link = CreateCommand("""
                UPDATE social.contact_link l
                SET connection_id=@connection_id, lifecycle_state='CONNECTED',
                    consent_at=COALESCE(l.consent_at,CURRENT_TIMESTAMP), last_transition_at=CURRENT_TIMESTAMP,
                    updated_at=CURRENT_TIMESTAMP
                FROM social.connection_request r
                WHERE r.connection_request_id=@request_id AND r.context_id='SCI_INVITATION'
                  AND r.recipient_member_id=@recipient_id AND r.status='ACCEPTED'
                  AND l.owner_member_id=r.recipient_member_id AND l.contact_member_id=r.sender_member_id
                  AND l.lifecycle_state='REQUEST_PENDING'
                """, transaction))
            {
                AddVarchar(link, "connection_id", savedConnectionId, 64);
                AddVarchar(link, "request_id", requestId, 64);
                AddVarchar(link, "recipient_id", recipientId, 64);
                await link.ExecuteNonQueryAsync(ct);
            }
            foreach (var contact in contacts)
            {
                await using var ensureContact = CreateCommand($"""
                    -- Prefer the owner's original import when the peer verified
                    -- their phone or email between import and acceptance.
                    UPDATE social.contact_link target
                    SET contact_member_id=@contact_member_id, connection_id=@connection_id,
                        lifecycle_state='CONNECTED', consent_at=CURRENT_TIMESTAMP, joined_at=CURRENT_TIMESTAMP,
                        last_transition_at=CURRENT_TIMESTAMP, updated_at=CURRENT_TIMESTAMP
                    WHERE target.contact_link_pk=(
                        SELECT matched.contact_link_pk FROM ({NpgsqlSocialCapitalRepository.MatchedImports}) matched
                        JOIN social.contact_link l ON l.contact_link_pk=matched.contact_link_pk
                        JOIN social.contact_record r ON r.contact_record_pk=l.contact_record_pk
                        WHERE matched.member_id=@contact_member_id AND r.status='ACTIVE'
                          AND (r.expires_at IS NULL OR r.expires_at>CURRENT_TIMESTAMP)
                        ORDER BY (l.lifecycle_state='INVITED') DESC, l.contact_link_pk LIMIT 1)
                      AND target.owner_member_id=@owner_member_id AND target.contact_member_id IS NULL
                      AND target.lifecycle_state IN ('ESTIMATED','INVITED')
                      AND NOT EXISTS (SELECT 1 FROM social.contact_link
                          WHERE owner_member_id=@owner_member_id AND contact_member_id=@contact_member_id);

                    WITH created_record AS (
                        INSERT INTO social.contact_record (
                            contact_record_id, owner_member_id, label_ciphertext, source_type, expires_at)
                        SELECT @contact_record_id, @owner_member_id, @label_ciphertext, 'MANUAL', NULL
                        WHERE NOT EXISTS (
                            SELECT 1 FROM social.contact_link
                            WHERE owner_member_id=@owner_member_id AND contact_member_id=@contact_member_id)
                        ON CONFLICT (contact_record_id) DO NOTHING
                        RETURNING contact_record_pk
                    )
                    INSERT INTO social.contact_link (
                        link_id, owner_member_id, contact_record_pk, contact_member_id,
                        connection_id, origin_type, lifecycle_state, consent_at, joined_at)
                    SELECT @link_id, @owner_member_id, contact_record_pk, @contact_member_id,
                           @connection_id, 'DISCOVERY', 'CONNECTED', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP
                    FROM created_record
                    ON CONFLICT (link_id) DO UPDATE SET
                        connection_id=EXCLUDED.connection_id, lifecycle_state='CONNECTED',
                        consent_at=COALESCE(social.contact_link.consent_at,CURRENT_TIMESTAMP),
                        joined_at=COALESCE(social.contact_link.joined_at,CURRENT_TIMESTAMP),
                        last_transition_at=CURRENT_TIMESTAMP, updated_at=CURRENT_TIMESTAMP;

                    UPDATE social.contact_link
                    SET connection_id=@connection_id, lifecycle_state='CONNECTED',
                        consent_at=COALESCE(consent_at,CURRENT_TIMESTAMP),
                        joined_at=COALESCE(joined_at,CURRENT_TIMESTAMP),
                        last_transition_at=CURRENT_TIMESTAMP, updated_at=CURRENT_TIMESTAMP
                    WHERE owner_member_id=@owner_member_id AND contact_member_id=@contact_member_id
                    """, transaction);
                AddVarchar(ensureContact, "contact_record_id", contact.ContactRecordId, 64);
                AddVarchar(ensureContact, "link_id", contact.LinkId, 64);
                AddVarchar(ensureContact, "owner_member_id", contact.OwnerMemberId, 64);
                AddVarchar(ensureContact, "contact_member_id", contact.ContactMemberId, 64);
                AddVarchar(ensureContact, "connection_id", savedConnectionId, 64);
                ensureContact.Parameters.Add(new NpgsqlParameter("label_ciphertext", NpgsqlDbType.Bytea) { Value = contact.LabelCiphertext });
                await ensureContact.ExecuteNonQueryAsync(ct);
            }
            await using (var score = CreateCommand("""
                SELECT nlp.enqueue_sci_scoring_job(
                    'sci_' || substr(md5(@request_id || ':' || state.owner_member_id),1,32),
                    state.owner_member_id, venture.venture_id, link.contact_member_id,
                    'CONNECTION_ACCEPTED', 'connection-accepted:' || @request_id || ':' || state.owner_member_id,
                    CURRENT_TIMESTAMP)
                FROM social.sci_member_state state
                JOIN core.venture venture ON venture.venture_pk=state.primary_venture_pk AND venture.status='ACTIVE'
                JOIN social.contact_link link ON link.owner_member_id=state.owner_member_id
                  AND link.connection_id=@connection_id AND link.lifecycle_state='CONNECTED'
                WHERE state.primary_intent_set_pk IS NOT NULL
                """, transaction))
            {
                AddVarchar(score, "request_id", requestId, 64);
                AddVarchar(score, "connection_id", savedConnectionId, 64);
                await score.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return (savedConnectionId, savedConversationId);
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task<Message> ICoreStore.SaveMessageAsync(string memberId, string conversationId, Contracts.MessageCreateRequest request, string idempotencyKey, string requestHash, CancellationToken ct)
    {
        var close = await OpenIfNeededAsync(ct);
        try
        {
            await using var transaction = await ((NpgsqlConnection)Database.GetDbConnection()).BeginAuditedTransactionAsync(ct);
            // A FILE message's upload is locked until commit, so it can only ever be attached to one message.
            if (request.FileAssetId is not null)
            {
                await using var lookup = CreateCommand("""
                    SELECT f.owner_member_id, f.purpose_code, f.blob_path, f.scan_status, f.lifecycle_status, f.expires_at,
                           (SELECT l.resource_id FROM storage.file_asset_link l
                            WHERE l.file_asset_id = f.file_asset_id AND l.resource_type = 'MESSAGE' AND l.removed_at IS NULL LIMIT 1) AS linked_message_id
                    FROM storage.file_asset f WHERE f.file_asset_id = @file_asset_id
                    FOR UPDATE OF f
                    """, transaction);
                AddVarchar(lookup, "file_asset_id", request.FileAssetId, 64);
                FileAsset? asset = null; string? linkedMessageId = null;
                await using (var reader = await lookup.ExecuteReaderAsync(ct))
                {
                    if (await reader.ReadAsync(ct))
                    {
                        asset = new FileAsset
                        {
                            FileAssetId = request.FileAssetId, OwnerMemberId = GetNullableString(reader, "owner_member_id"), PurposeCode = reader.GetString(reader.GetOrdinal("purpose_code")),
                            BlobPath = reader.GetString(reader.GetOrdinal("blob_path")), ScanStatus = reader.GetString(reader.GetOrdinal("scan_status")),
                            LifecycleStatus = reader.GetString(reader.GetOrdinal("lifecycle_status")), ExpiresAt = GetNullableInstant(reader, "expires_at")
                        };
                        linkedMessageId = GetNullableString(reader, "linked_message_id");
                    }
                }
                ChatFiles.EnsureAttachable(asset, linkedMessageId, memberId, conversationId, request.MessageId, DateTimeOffset.UtcNow);
            }
            await using var command = CreateCommand("SELECT * FROM chat.save_message(@message_id, @conversation_id, @sender_id, @message_type, @body, @client_sent_at, @idempotency_key, @request_hash, @idempotency_expires_at, @sync_expires_at)", transaction);
            AddVarchar(command, "message_id", request.MessageId, 64); AddVarchar(command, "conversation_id", conversationId, 64); AddVarchar(command, "sender_id", memberId, 64); AddVarchar(command, "message_type", request.MessageType, 20);
            command.Parameters.Add(new NpgsqlParameter("body", NpgsqlDbType.Text) { Value = request.Body is null ? DBNull.Value : request.Body });
            command.Parameters.Add(new NpgsqlParameter("client_sent_at", NpgsqlDbType.TimestampTz) { Value = request.ClientSentAt is null ? DBNull.Value : request.ClientSentAt.Value.ToUniversalTime() });
            AddVarchar(command, "idempotency_key", idempotencyKey, 128); AddChar(command, "request_hash", requestHash);
            AddTimestamp(command, "idempotency_expires_at", DateTimeOffset.UtcNow.AddHours(24)); AddTimestamp(command, "sync_expires_at", DateTimeOffset.UtcNow.AddDays(30));
            Message message;
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("save_message returned no result.");
                message = new Message
                {
                    MessageId = reader.GetString(reader.GetOrdinal("message_id")), ConversationId = reader.GetString(reader.GetOrdinal("conversation_id")), SenderMemberId = reader.GetString(reader.GetOrdinal("sender_member_id")),
                    MessageType = reader.GetString(reader.GetOrdinal("message_type")), Body = GetNullableString(reader, "body"), ClientSentAt = GetNullableInstant(reader, "client_sent_at"),
                    ServerSequence = reader.GetInt64(reader.GetOrdinal("server_sequence")), ModerationStatus = reader.GetString(reader.GetOrdinal("moderation_status")), DeletedAt = GetNullableInstant(reader, "deleted_at"),
                    CreatedAt = GetInstant(reader, "created_at"), UpdatedAt = GetInstant(reader, "updated_at"), RowVersion = reader.GetInt64(reader.GetOrdinal("row_version"))
                };
            }

            // chat.save_message writes MessageCreated.v1 to the outbox itself (DB v2.7), so Core adds no event here.
            if (request.FileAssetId is not null)
            {
                // A replay finds the link already there. Once sent, the upload no longer expires.
                await using var link = CreateCommand("""
                    INSERT INTO storage.file_asset_link(file_asset_id, resource_type, resource_id, relationship_type, linked_by)
                    VALUES (@file_asset_id, 'MESSAGE', @message_id, 'PRIMARY', @member_id)
                    ON CONFLICT (file_asset_id, resource_type, resource_id, relationship_type) DO NOTHING;
                    UPDATE storage.file_asset SET expires_at = NULL, updated_at = CURRENT_TIMESTAMP
                    WHERE file_asset_id = @file_asset_id AND expires_at IS NOT NULL;
                    """, transaction);
                AddVarchar(link, "file_asset_id", request.FileAssetId, 64); AddVarchar(link, "message_id", message.MessageId, 64); AddVarchar(link, "member_id", memberId, 64);
                await link.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return message;
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task ICoreStore.LockEventResourceAsync(string eventId, CancellationToken ct)
    {
        // Concurrent participants share this lock. Admin changes take the exclusive event lock.
        if (Database.CurrentTransaction is null) return;
        var resource = "event-write:" + eventId;
        await Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({resource}, 0))", ct);
    }

    async Task<bool> ICoreStore.CanReceiveCommitAsync(string recipient, string sender, string eventId, string policy, long? matchId, CancellationToken ct)
    {
        if (!Database.IsRelational()) return false;
        await using var command = CreateCommand("""
            SELECT CASE WHEN @policy='sci' THEN EXISTS (
                SELECT 1 FROM social.contact_link l
                JOIN social.sci_active_connection a ON a.contact_link_pk=l.contact_link_pk AND a.owner_member_id=l.owner_member_id
                JOIN social.sci_contact_projection p ON p.contact_link_pk=l.contact_link_pk AND p.owner_member_id=l.owner_member_id
                WHERE l.owner_member_id=@recipient AND l.contact_member_id=@sender
                  AND p.counts_in_sci AND p.projection_state='ACTIVE' AND p.lifecycle_state='CONNECTED')
            WHEN @policy='above70' THEN EXISTS (
                SELECT 1 FROM nlp.nlp_match_result m JOIN nlp.match_request r ON r.request_id=m.request_id
                WHERE m.match_result_id=@match_id AND m.requester_id=@sender AND m.candidate_id=@recipient
                  AND r.context_id=@event_id AND m.policy_status='ELIGIBLE' AND m.final_score>=0.70)
            ELSE false END
            """);
        AddVarchar(command, "policy", policy, 16);
        AddVarchar(command, "sender", sender, 64);
        AddVarchar(command, "recipient", recipient, 64);
        AddVarchar(command, "event_id", eventId, 64);
        command.Parameters.Add("match_id", NpgsqlDbType.Bigint).Value = (object?)matchId ?? DBNull.Value;
        var close = await OpenIfNeededAsync(ct);
        try { return await command.ExecuteScalarAsync(ct) is true; }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    // Non-relational fixtures have no NLP tables. Unknown members fail closed.
    public HashSet<(string Member, string Event)> InMemoryReadyIntents { get; } = [];

    async Task<(Contracts.PrimaryIntentStatus Primary, bool EventReady)> ICoreStore.ReadIntentAsync(string memberId, string? eventId, CancellationToken ct)
    {
        if (!Database.IsRelational())
            return (new(InMemoryReadyIntents.Any(x => x.Member == memberId) ? "READY" : "MISSING"),
                eventId is not null && InMemoryReadyIntents.Contains((memberId, eventId)));
        await using var command = CreateCommand("""
            SELECT i.intent_status,i.venture_id,o.original_text,w.original_text,
                   ARRAY(SELECT jsonb_array_elements_text(CASE WHEN jsonb_typeof(r.structured_intent_json->'tags')='array'
                       THEN r.structured_intent_json->'tags' ELSE '[]'::jsonb END)),
                   coalesce((SELECT n.status='MATCH_READY' AND NOT n.contains_pii AND n.expires_at>CURRENT_TIMESTAMP
                       FROM nlp.nlp_intent n WHERE n.member_id=@member AND n.context_id=@event AND n.intent_type='WANT'
                         AND n.venture_intent_set_pk IS NULL ORDER BY n.updated_at DESC,n.intent_id DESC LIMIT 1),false),
                   '"'||md5(r.intent_set_id)||'-'||r.row_version||'"'
            FROM social.vw_primary_intent i
            LEFT JOIN nlp.venture_intent_set r ON r.intent_set_id=i.intent_set_id AND r.owner_member_id=i.member_id
            LEFT JOIN nlp.nlp_intent o ON o.intent_id=i.offer_id AND o.member_id=i.member_id
            LEFT JOIN nlp.nlp_intent w ON w.intent_id=i.want_id AND w.member_id=i.member_id
            WHERE i.member_id=@member
            """);
        AddVarchar(command,"member",memberId,64);
        AddNullableVarchar(command,"event",eventId,64);
        var close = await OpenIfNeededAsync(ct);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return (new("MISSING"),false);
            var status = reader.GetString(0);
            var venture = GetNullableString(reader,"venture_id");
            return (status == "READY"
                ? new Contracts.PrimaryIntentStatus(status,venture,reader.GetString(2),reader.GetString(3),reader.GetFieldValue<string[]>(4),reader.GetString(6))
                : new Contracts.PrimaryIntentStatus(status,venture),reader.GetBoolean(5));
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task<bool> ICoreStore.RemovePrimaryIntentAsync(string memberId, string version, CancellationToken ct)
    {
        if (!Database.IsRelational()) return false;
        await using var command = CreateCommand("SELECT social.remove_primary_intent(@member,@version)");
        AddVarchar(command,"member",memberId,64);
        command.Parameters.AddWithValue("version",NpgsqlDbType.Text,version);
        var close = await OpenIfNeededAsync(ct);
        try { return await command.ExecuteScalarAsync(ct) is true; }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task<bool> ICoreStore.RetryScoringAsync(string memberId, CancellationToken ct)
    {
        if (!Database.IsRelational()) return false;
        await using var command = CreateCommand("SELECT social.retry_initial_scoring(@member,false)");
        AddVarchar(command,"member",memberId,64);
        var close = await OpenIfNeededAsync(ct);
        try { return await command.ExecuteScalarAsync(ct) is true; }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task<DateTimeOffset?> ICoreStore.ReadyUntilAsync(string memberId, string intentId, CancellationToken ct)
    {
        if (!Database.IsRelational()) return null;
        await using var command = CreateCommand("""
            SELECT expires_at FROM nlp.nlp_intent WHERE member_id=@member AND intent_id=@intent
              AND context_id='GENERAL' AND intent_type='WANT' AND status='MATCH_READY' AND NOT contains_pii AND venture_intent_set_pk IS NULL
              AND expires_at>CURRENT_TIMESTAMP
            """);
        AddVarchar(command, "member", memberId, 64);
        AddVarchar(command, "intent", intentId, 64);
        var close = await OpenIfNeededAsync(ct);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct) ? GetInstant(reader, "expires_at") : null;
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task<IReadOnlyList<MatchScore>> ICoreStore.GetMatchScoresAsync(long[] matchResultIds, CancellationToken ct)
    {
        if (!Database.IsRelational() || matchResultIds.Length == 0) return [];
        await using var command = CreateCommand("SELECT match_result_id, requester_id, candidate_id, final_score FROM nlp.nlp_match_result WHERE match_result_id = ANY(@ids) AND policy_status = 'ELIGIBLE'");
        command.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = matchResultIds });
        var close = await OpenIfNeededAsync(ct);
        try
        {
            var scores = new List<MatchScore>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) scores.Add(new MatchScore(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetDecimal(3)));
            return scores;
        }
        // The score is optional; without read access to the NLP schema it is simply left out.
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege) { return []; }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task<IReadOnlyList<string>> ICoreStore.GetActiveVentureIdsAsync(string memberId, CancellationToken ct)
    {
        if (!Database.IsRelational()) return [];
        await using var command = CreateCommand("SELECT venture_id FROM core.venture WHERE owner_member_id = @member_id AND status = 'ACTIVE'");
        AddVarchar(command, "member_id", memberId, 64);
        var close = await OpenIfNeededAsync(ct);
        try
        {
            var ids = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) ids.Add(reader.GetString(0));
            return ids;
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task<IReadOnlyList<Contracts.ExportIntent>> ICoreStore.GetMemberIntentsAsync(string memberId, CancellationToken ct, bool sharingOnly)
    {
        if (!Database.IsRelational()) return [];
        await using var command = CreateCommand("""
            SELECT intent_id, context_id, intent_type, original_text, status, category, industry, geography, expires_at, created_at
            FROM nlp.nlp_intent n WHERE member_id = @member_id AND (NOT @sharing_only OR
                (n.venture_intent_set_pk IS NULL AND NOT n.contains_pii AND (
                    (n.context_id='GENERAL' AND EXISTS (SELECT 1 FROM core.live_preference p
                        WHERE p.member_id=n.member_id AND NOT p.paused AND p.general_until>CURRENT_TIMESTAMP))
                    OR EXISTS (SELECT 1 FROM event.live_mode_session l WHERE l.member_id=n.member_id
                        AND l.event_id=n.context_id AND l.status='ACTIVE' AND l.active_until>CURRENT_TIMESTAMP))))
            ORDER BY created_at DESC
            """);
        command.Parameters.AddWithValue("sharing_only",sharingOnly);
        AddVarchar(command, "member_id", memberId, 64);
        var close = await OpenIfNeededAsync(ct);
        try
        {
            var intents = new List<Contracts.ExportIntent>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                intents.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    GetNullableString(reader, "category"), GetNullableString(reader, "industry"), GetNullableString(reader, "geography"), GetInstant(reader, "expires_at"), GetInstant(reader, "created_at")));
            return intents;
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task<IReadOnlyList<(string RequesterId, string CandidateId)>?> ICoreStore.GetEventMatchPairsAsync(string eventId, CancellationToken ct)
    {
        if (!Database.IsRelational()) return null;
        // Each pair once, whichever member asked: A matched B and B matched A count as one match.
        await using var command = CreateCommand("""
            SELECT DISTINCT LEAST(r.requester_id, r.candidate_id), GREATEST(r.requester_id, r.candidate_id)
            FROM nlp.nlp_match_result r JOIN nlp.match_request q ON q.request_id = r.request_id
            WHERE q.context_id = @event_id AND r.policy_status = 'ELIGIBLE'
            """);
        AddVarchar(command, "event_id", eventId, 64);
        var close = await OpenIfNeededAsync(ct);
        try
        {
            var pairs = new List<(string, string)>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) pairs.Add((reader.GetString(0), reader.GetString(1)));
            return pairs;
        }
        // Matches are optional in the report; without read access to the NLP schema they are left out.
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege) { return null; }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    async Task<MessageReceipt> ICoreStore.SaveMessageReceiptAsync(string memberId, string messageId, Contracts.MessageReceiptRequest request, string idempotencyKey, string requestHash, CancellationToken ct)
    {
        await using var command = CreateCommand("SELECT * FROM chat.save_message_receipt(@message_id, @member_id, @delivered_at, @read_at, @idempotency_key, @request_hash, @idempotency_expires_at, @sync_expires_at)");
        AddVarchar(command, "message_id", messageId, 64); AddVarchar(command, "member_id", memberId, 64);
        command.Parameters.Add(new NpgsqlParameter("delivered_at", NpgsqlDbType.TimestampTz) { Value = request.DeliveredAt is null ? DBNull.Value : request.DeliveredAt.Value.ToUniversalTime() });
        command.Parameters.Add(new NpgsqlParameter("read_at", NpgsqlDbType.TimestampTz) { Value = request.ReadAt is null ? DBNull.Value : request.ReadAt.Value.ToUniversalTime() });
        AddVarchar(command, "idempotency_key", idempotencyKey, 128); AddChar(command, "request_hash", requestHash);
        AddTimestamp(command, "idempotency_expires_at", DateTimeOffset.UtcNow.AddHours(24)); AddTimestamp(command, "sync_expires_at", DateTimeOffset.UtcNow.AddDays(30));
        var close = await OpenIfNeededAsync(ct);
        try
        {
            await using var transaction = await ((NpgsqlConnection)Database.GetDbConnection()).BeginAuditedTransactionAsync(ct);
            command.Transaction = transaction;
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("save_message_receipt returned no result.");
            var result = new MessageReceipt { MessageId = reader.GetString(reader.GetOrdinal("message_id")), MemberId = reader.GetString(reader.GetOrdinal("member_id")), DeliveredAt = GetNullableInstant(reader, "delivered_at"), ReadAt = GetNullableInstant(reader, "read_at"), UpdatedAt = GetInstant(reader, "updated_at") };
            await reader.DisposeAsync();
            await transaction.CommitAsync(ct);
            return result;
        }
        finally { if (close) await Database.CloseConnectionAsync(); }
    }

    private NpgsqlCommand CreateCommand(string sql, NpgsqlTransaction? transaction = null) => new(sql, (NpgsqlConnection)Database.GetDbConnection(), transaction ?? (NpgsqlTransaction?)Database.CurrentTransaction?.GetDbTransaction());
    private async Task<bool> OpenIfNeededAsync(CancellationToken ct) { var close = Database.GetDbConnection().State != ConnectionState.Open; if (close) await Database.OpenConnectionAsync(ct); return close; }
    private static void AddVarchar(NpgsqlCommand command, string name, string value, int size) => command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Varchar) { Size = size, Value = value });
    private static void AddNullableVarchar(NpgsqlCommand command, string name, string? value, int size) => command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Varchar) { Size = size, Value = value is null ? DBNull.Value : value });
    private static void AddNullableText(NpgsqlCommand command, string name, string? value) => command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value is null ? DBNull.Value : value });
    private static void AddChar(NpgsqlCommand command, string name, string value) => command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Char) { Size = 64, Value = value });
    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) => command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value.ToUniversalTime() });
    private static string? GetNullableString(DbDataReader reader, string name) { var i = reader.GetOrdinal(name); return reader.IsDBNull(i) ? null : reader.GetString(i); }
    private static DateTimeOffset GetInstant(DbDataReader reader, string name) => new(DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal(name)), DateTimeKind.Utc));
    private static DateTimeOffset? GetNullableInstant(DbDataReader reader, string name) { var i = reader.GetOrdinal(name); return reader.IsDBNull(i) ? null : new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(i), DateTimeKind.Utc)); }

    // Ensure even a single EF write has a transaction for SET LOCAL attribution.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        if (CurrentActor.Id is not null && Database.IsRelational()) Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (CurrentActor.Id is not null && Database.IsRelational()) Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder conventions)
    {
        // PostgreSQL timestamptz preserves UTC instants at microsecond precision; bit maps to boolean.
        conventions.Properties<DateTimeOffset>().HaveColumnType("timestamp with time zone").HavePrecision(6);
        conventions.Properties<DateTimeOffset?>().HaveColumnType("timestamp with time zone").HavePrecision(6);
        conventions.Properties<bool>().HaveColumnType("boolean");
        conventions.Properties<bool?>().HaveColumnType("boolean");
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Community>(e => { e.ToTable("community", "core"); e.HasKey(x => x.CommunityId); e.Property(x => x.CommunityId).HasMaxLength(64); e.Property(x => x.Name).HasMaxLength(200); e.Property(x => x.Status).HasMaxLength(24); e.Property(x => x.DefaultLocale).HasMaxLength(16); ConfigureVersion(e.Property(x => x.RowVersion)); });
        model.Entity<AdminPrincipal>(e => { e.ToTable("admin_principal", "iam"); e.HasKey(x => x.AdminPrincipalKey); e.Property(x => x.AdminPrincipalKey).UseIdentityByDefaultColumn(); e.Property(x => x.AdminPrincipalId).HasMaxLength(64); e.Property(x => x.IdentityProvider).HasMaxLength(32); e.Property(x => x.ProviderTenantId).HasMaxLength(128); e.Property(x => x.ProviderSubjectHash).HasColumnType("character(64)").IsFixedLength(); e.Property(x => x.ProviderSubjectCiphertext).HasColumnType("bytea"); e.Property(x => x.DisplayName).HasMaxLength(200); e.Property(x => x.Status).HasMaxLength(16); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => x.AdminPrincipalId).IsUnique(); e.HasIndex(x => new { x.IdentityProvider, x.ProviderTenantId, x.ProviderSubjectHash }).IsUnique(); });
        model.Entity<AdminCommunityAccess>(e => { e.ToTable("admin_community_access", "iam"); e.HasKey(x => x.AdminCommunityAccessId); e.Property(x => x.AdminCommunityAccessId).UseIdentityByDefaultColumn(); e.Property(x => x.AdminPrincipalId).HasMaxLength(64); e.Property(x => x.CommunityId).HasMaxLength(64); e.Property(x => x.RoleCode).HasMaxLength(64); e.Property(x => x.Status).HasMaxLength(16); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.AdminPrincipalId, x.CommunityId }); });
        model.Entity<AdminEventAccess>(e =>
        {
            e.ToTable("admin_event_access", "iam");
            e.HasKey(x => x.AdminEventAccessId);
            e.Property(x => x.AdminEventAccessId).UseIdentityByDefaultColumn();
            e.Property(x => x.AdminPrincipalId).HasMaxLength(64);
            e.Property(x => x.EventId).HasMaxLength(64);
            e.Property(x => x.PermissionCode).HasMaxLength(32);
            ConfigureVersion(e.Property(x => x.RowVersion));
            e.HasIndex(x => new { x.AdminPrincipalId, x.EventId, x.PermissionCode }).IsUnique();
        });
        model.Entity<AuditEvent>(e => { e.ToTable("audit_event", "ops"); e.HasKey(x => x.AuditEventId); e.Property(x => x.AuditEventId).UseIdentityByDefaultColumn(); e.Property(x => x.CommunityId).HasMaxLength(64); e.Property(x => x.ActorType).HasMaxLength(24); e.Property(x => x.ActorId).HasMaxLength(64); e.Property(x => x.Action).HasMaxLength(128); e.Property(x => x.ResourceType).HasMaxLength(64); e.Property(x => x.ResourceId).HasMaxLength(64); e.Property(x => x.Outcome).HasMaxLength(16); e.Property(x => x.CorrelationId).HasMaxLength(64); e.Property(x => x.MetadataJson).HasColumnType("jsonb"); e.HasIndex(x => new { x.CommunityId, x.OccurredAt }); });
        model.Entity<MemberAccount>(e => { e.ToTable("member", "iam"); e.HasKey(x => x.MemberId); e.Property(x => x.MemberId).HasMaxLength(64); e.Property(x => x.CommunityId).HasMaxLength(64); e.Property(x => x.Status).HasMaxLength(24); });
        model.Entity<MemberProfile>(e => { e.ToTable("member_profile", "core"); e.HasKey(x => x.MemberId); e.Property(x => x.MemberId).HasMaxLength(64); e.Property(x => x.DisplayName).HasMaxLength(150); e.Property(x => x.Headline).HasMaxLength(240); e.Property(x => x.Biography).HasColumnName("professional_summary").HasMaxLength(2000); e.Property(x => x.ProfessionalDetailsJson).HasColumnName("professional_details").HasColumnType("jsonb"); e.Property(x => x.OfferingsJson).HasColumnName("offerings").HasColumnType("jsonb"); e.Property(x => x.Sector).HasColumnName("role_category").HasMaxLength(64); e.Property(x => x.Status).HasColumnName("profile_status").HasMaxLength(24); e.Property(x => x.Visibility).HasMaxLength(20); e.Property(x => x.CompletenessScore).HasPrecision(5, 2); ConfigureVersion(e.Property(x => x.Version).HasColumnName("row_version")); });
        model.Entity<Sector>(e => { e.ToTable("sector", "core"); e.HasKey(x => x.SectorCode); e.Property(x => x.SectorCode).HasMaxLength(64); e.Property(x => x.ParentSectorCode).HasMaxLength(64); e.Property(x => x.Name).HasMaxLength(150); e.Property(x => x.Status).HasMaxLength(16); });
        model.Entity<MemberSector>(e => { e.ToTable("member_sector", "core"); e.HasKey(x => new { x.MemberId, x.SectorCode }); e.Property(x => x.MemberId).HasMaxLength(64); e.Property(x => x.SectorCode).HasMaxLength(64); e.Property(x => x.CustomSectorName).HasMaxLength(150); e.HasIndex(x => x.MemberId).IsUnique().HasFilter("is_primary IS TRUE"); });
        model.Entity<SectorQuestionnaire>(e => { e.ToTable("sector_questionnaire", "core"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("sector_questionnaire_id").UseIdentityByDefaultColumn(); e.Property(x => x.QuestionnaireId).HasColumnName("questionnaire_api_id").HasMaxLength(64); e.Property(x => x.SectorCode).HasMaxLength(64); e.Property(x => x.Status).HasMaxLength(16); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => x.QuestionnaireId).IsUnique(); });
        model.Entity<ProfileQuestion>(e => { e.ToTable("profile_question", "core"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("profile_question_id").UseIdentityByDefaultColumn(); e.Property(x => x.QuestionId).HasColumnName("question_api_id").HasMaxLength(64); e.Property(x => x.SectorCode).HasMaxLength(64); e.Property(x => x.QuestionCode).HasMaxLength(64); e.Property(x => x.Prompt).HasMaxLength(500); e.Property(x => x.AnswerType).HasMaxLength(24); e.Property(x => x.ConfigurationJson).HasColumnType("jsonb"); e.Property(x => x.Status).HasMaxLength(16); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => x.QuestionId).IsUnique(); });
        model.Entity<SectorQuestionnaireQuestion>(e => { e.ToTable("sector_questionnaire_question", "core"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("sector_questionnaire_question_id").UseIdentityByDefaultColumn(); e.HasIndex(x => new { x.SectorQuestionnaireId, x.DefinitionVersion, x.ProfileQuestionId }).IsUnique(); });
        model.Entity<MemberQuestionnaireResponse>(e => { e.ToTable("member_questionnaire_response", "core"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("member_questionnaire_response_id").UseIdentityByDefaultColumn(); e.Property(x => x.ResponseId).HasColumnName("response_api_id").HasMaxLength(64); e.Property(x => x.MemberId).HasMaxLength(64); e.Property(x => x.Status).HasMaxLength(20); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => x.ResponseId).IsUnique(); e.HasIndex(x => new { x.MemberId, x.SectorQuestionnaireId, x.DefinitionVersion }).IsUnique(); });
        model.Entity<MemberQuestionAnswer>(e => { e.ToTable("member_question_answer", "core"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("member_question_answer_id").UseIdentityByDefaultColumn(); e.Property(x => x.AnswerId).HasColumnName("answer_api_id").HasMaxLength(64); e.Property(x => x.ResponseId).HasColumnName("member_questionnaire_response_id"); e.Property(x => x.QuestionId).HasColumnName("profile_question_id"); e.Property(x => x.AnswerJson).HasColumnType("jsonb"); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => x.AnswerId).IsUnique(); e.HasIndex(x => new { x.ResponseId, x.QuestionId }).IsUnique(); e.HasOne(x => x.Response).WithMany().HasForeignKey(x => x.ResponseId); });
        model.Entity<MemberProfileImage>(e => { e.ToTable("member_profile_image", "core"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("profile_image_id").UseIdentityAlwaysColumn(); e.Property(x => x.ImageId).HasColumnName("image_api_id").HasMaxLength(64); e.Property(x => x.MemberId).HasMaxLength(64); e.Property(x => x.OriginalBlobPath).HasColumnName("source_blob_path").HasMaxLength(1024); e.Property(x => x.DisplayBlobPath).HasMaxLength(1024); e.Property(x => x.ThumbnailBlobPath).HasMaxLength(1024); e.Property(x => x.DeclaredContentType).HasColumnName("content_type").HasMaxLength(100); e.Property(x => x.ContentLength).HasColumnName("size_bytes"); e.Property(x => x.ContentSha256).HasColumnType("character(64)").IsFixedLength(); e.Property(x => x.Status).HasMaxLength(24); e.Property(x => x.FailureCode).HasColumnName("rejection_reason").HasMaxLength(240); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => x.ImageId).IsUnique(); e.HasIndex(x => new { x.MemberId, x.CreatedAt }); });
        model.Entity<MemberIdentity>(e => { e.ToTable("member_identity", "iam"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("member_identity_id").UseIdentityByDefaultColumn(); e.Property(x => x.MemberId).HasMaxLength(64); e.Property(x => x.Provider).HasMaxLength(32); e.Property(x => x.ProviderSubjectHash).HasColumnType("character(64)").IsFixedLength(); e.Property(x => x.ProviderSubjectCiphertext).HasColumnType("bytea"); e.Property(x => x.DisplayHint).HasMaxLength(80); e.Property(x => x.Status).HasMaxLength(16); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.Provider, x.ProviderSubjectHash }).IsUnique(); });
        model.Entity<ConsentPolicy>(e => { e.ToTable("consent_policy", "consent"); e.HasKey(x => x.PolicyId); e.Property(x => x.PolicyId).HasMaxLength(64); e.Property(x => x.PurposeCode).HasMaxLength(64); e.Property(x => x.Version).HasMaxLength(32); e.Property(x => x.ContentHash).HasColumnType("character(64)").IsFixedLength(); ConfigureVersion(e.Property(x => x.RowVersion)); });
        model.Entity<MemberConsent>(e => { e.ToTable("member_consent", "consent"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("member_consent_id").UseIdentityByDefaultColumn(); e.Property(x => x.MemberId).HasMaxLength(64); e.Property(x => x.PolicyId).HasMaxLength(64); e.Property(x => x.EvidenceJson).HasColumnType("jsonb"); e.HasIndex(x => new { x.MemberId, x.PolicyId, x.CapturedAt }); });
        model.Entity<EventMatchingPolicy>(e => { e.ToTable("event_matching_policy", "event"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("event_matching_policy_id").UseIdentityByDefaultColumn(); e.Property(x => x.EventId).HasMaxLength(64); e.Property(x => x.Status).HasMaxLength(16); e.Property(x => x.CheckInRequired).HasColumnName("check_in_required"); e.HasIndex(x => new { x.EventId, x.Status }); });
        model.Entity<EventRecord>(e => { e.ToTable("event", "event"); e.HasKey(x => x.EventId); e.Property(x => x.EventId).HasMaxLength(64); e.Property(x => x.CommunityId).HasMaxLength(64); e.Property(x => x.VenueId).HasMaxLength(64); e.Property(x => x.HostMemberId).HasMaxLength(64); e.Property(x => x.Origin).HasMaxLength(16); e.Property(x => x.Name).HasMaxLength(250); e.Property(x => x.Theme).HasMaxLength(120); e.Property(x => x.VenuePackageId).HasMaxLength(64); e.Property(x => x.CustomVenueText).HasMaxLength(300); e.Property(x => x.Status).HasMaxLength(24); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.CommunityId, x.Status, x.StartsAt }); e.HasIndex(x => new { x.HostMemberId, x.StartsAt }); });
        model.Entity<Venue>(e => { e.ToTable("venue", "event"); e.HasKey(x => x.VenueId); e.Property(x => x.Availability).HasMaxLength(16); e.Property(x => x.VenueId).HasMaxLength(64); e.Property(x => x.CommunityId).HasMaxLength(64); e.Property(x => x.Name).HasMaxLength(200); e.Property(x => x.City).HasMaxLength(120); e.Property(x => x.Region).HasMaxLength(120); e.Property(x => x.CountryCode).HasColumnType("character(2)").IsFixedLength(); e.Property(x => x.TimezoneId).HasMaxLength(64); e.Property(x => x.Status).HasMaxLength(16); e.Property(x => x.VenueType).HasMaxLength(80); e.Property(x => x.Cuisines).HasColumnType("text[]"); e.Property(x => x.Description).HasMaxLength(500); e.Property(x => x.VenueGroup).HasMaxLength(120); e.Property(x => x.Locality).HasMaxLength(120); e.Property(x => x.Address).HasMaxLength(300); e.Property(x => x.ContactPhone).HasMaxLength(32); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.CommunityId, x.Status, x.Name }); });
        model.Entity<VenuePackage>(e => { e.ToTable("venue_package", "event"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("venue_package_pk").UseIdentityAlwaysColumn(); e.Property(x => x.VenuePackageId).HasMaxLength(64); e.Property(x => x.VenueId).HasMaxLength(64); e.Property(x => x.Name).HasMaxLength(120); e.Property(x => x.Description).HasMaxLength(500); e.Property(x => x.Currency).HasColumnType("character(3)").IsFixedLength(); e.Property(x => x.Status).HasMaxLength(16); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => x.VenuePackageId).IsUnique(); e.HasIndex(x => new { x.VenueId, x.Status }); });
        model.Entity<EventRegistration>(e => { e.ToTable("event_registration", "event"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("event_registration_id").UseIdentityByDefaultColumn(); e.Property(x => x.InvitedByMemberId).HasMaxLength(64); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.EventId, x.MemberId }).IsUnique(); });
        model.Entity<LivePreference>(e =>
        {
            e.Property(x => x.GeneralShareId).HasMaxLength(64);
            e.ToTable("live_preference", "core");
            e.HasKey(x => x.MemberId);
            ConfigureVersion(e.Property(x => x.RowVersion));
        });
        model.Entity<LiveModeSession>(e => { e.ToTable("live_mode_session", "event"); e.HasKey(x => x.SessionId); e.Property(x => x.SessionId).HasColumnName("live_session_id").HasMaxLength(64); e.Property(x => x.StartedAt).HasColumnName("activated_at"); e.Property(x => x.RevokedAt).HasColumnName("disabled_at"); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.EventId, x.MemberId, x.Status }); });
        model.Entity<EventPresence>(e => { e.ToTable("event_presence", "event"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("presence_id").UseIdentityByDefaultColumn(); e.Property(x => x.SessionId).HasColumnName("live_session_id").HasMaxLength(64); e.Property(x => x.CoarseCell).HasMaxLength(32); e.HasIndex(x => new { x.SessionId, x.ExpiresAt }); });
        model.Entity<ConnectionRequest>(e => { e.ToTable("connection_request", "social"); e.HasKey(x => x.RequestId); e.Property(x => x.RequestId).HasColumnName("connection_request_id").HasMaxLength(64); e.Property(x => x.CreationHash).HasMaxLength(64); e.Property(x => x.NearbyId).HasMaxLength(64); e.Property(x => x.RepeatConnectionId).HasColumnName("repeat_connection_id").HasMaxLength(64); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.RecipientMemberId, x.Status, x.ExpiresAt }); });
        model.Entity<Connection>(e => { e.ToTable("connection", "social"); e.HasKey(x => x.ConnectionId); e.Property(x => x.ConnectionId).HasMaxLength(64); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.MemberLowId, x.MemberHighId }).IsUnique(); });
        model.Entity<MemberBlock>(e => { e.ToTable("member_block", "social"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("block_id").UseIdentityByDefaultColumn(); e.HasIndex(x => new { x.BlockerMemberId, x.BlockedMemberId }); });
        model.Entity<Conversation>(e => { e.ToTable("conversation", "chat"); e.HasKey(x => x.ConversationId); e.Property(x => x.ConversationId).HasMaxLength(64); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => x.ConnectionId).IsUnique(); });
        model.Entity<ConversationParticipant>(e => { e.ToTable("conversation_participant", "chat"); e.HasKey(x => new { x.ConversationId, x.MemberId }); });
        model.Entity<Message>(e => { e.ToTable("message", "chat"); e.HasKey(x => x.MessageId); e.Property(x => x.MessageId).HasMaxLength(64); e.Property(x => x.Body).HasColumnType("text"); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.ConversationId, x.ServerSequence }).IsUnique(); });
        model.Entity<MessageReceipt>(e => { e.ToTable("message_receipt", "chat"); e.HasKey(x => new { x.MessageId, x.MemberId }); });
        model.Entity<FileAsset>(e => { e.ToTable("file_asset", "storage"); e.HasKey(x => x.FileAssetId); e.Property(x => x.FileAssetId).HasMaxLength(64); e.Property(x => x.CommunityId).HasMaxLength(64); e.Property(x => x.OwnerMemberId).HasMaxLength(64); e.Property(x => x.PurposeCode).HasMaxLength(32); e.Property(x => x.ContainerName).HasMaxLength(128); e.Property(x => x.BlobPath).HasMaxLength(1024); e.Property(x => x.BlobPathHash).HasColumnType("character(64)").IsFixedLength(); e.Property(x => x.FileName).HasMaxLength(255); e.Property(x => x.MediaType).HasMaxLength(128); e.Property(x => x.Sha256).HasColumnType("character(64)").IsFixedLength(); e.Property(x => x.Classification).HasMaxLength(24); e.Property(x => x.ScanStatus).HasMaxLength(24); e.Property(x => x.LifecycleStatus).HasMaxLength(20); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => x.BlobPathHash).IsUnique(); });
        model.Entity<FileAssetLink>(e => { e.ToTable("file_asset_link", "storage"); e.HasKey(x => x.FileAssetLinkId); e.Property(x => x.FileAssetLinkId).UseIdentityByDefaultColumn(); e.Property(x => x.FileAssetId).HasMaxLength(64); e.Property(x => x.ResourceType).HasMaxLength(32); e.Property(x => x.ResourceId).HasMaxLength(64); e.Property(x => x.RelationshipType).HasMaxLength(32); e.Property(x => x.LinkedBy).HasMaxLength(64); e.HasIndex(x => new { x.ResourceType, x.ResourceId, x.RemovedAt }); });
        model.Entity<ProfileFieldVisibility>(e => { e.ToTable("profile_field_visibility", "core"); e.HasKey(x => new { x.MemberId, x.FieldCode }); e.Property(x => x.MemberId).HasMaxLength(64); e.Property(x => x.FieldCode).HasMaxLength(64); e.Property(x => x.Audience).HasMaxLength(24); ConfigureVersion(e.Property(x => x.RowVersion)); });
        model.Entity<NotificationPreference>(e => { e.ToTable("notification_preference", "notification"); e.HasKey(x => new { x.MemberId, x.PurposeCode }); ConfigureVersion(e.Property(x => x.RowVersion)); });
        model.Entity<MemberDevice>(e => { e.ToTable("member_device", "iam"); e.HasKey(x => x.DeviceId); e.Property(x => x.DeviceId).HasMaxLength(64); e.Property(x => x.MemberId).HasMaxLength(64); e.Property(x => x.Platform).HasMaxLength(16); e.Property(x => x.AppVersion).HasMaxLength(32); e.Property(x => x.Status).HasMaxLength(20); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.MemberId, x.Status }); });
        // The foreign key makes EF insert a new device before its token in one save.
        model.Entity<PushToken>(e => { e.ToTable("push_token", "notification"); e.HasKey(x => x.PushTokenId); e.Property(x => x.PushTokenId).UseIdentityByDefaultColumn(); e.Property(x => x.DeviceId).HasMaxLength(64); e.Property(x => x.Provider).HasMaxLength(24); e.Property(x => x.TokenCiphertext).HasColumnType("bytea"); e.Property(x => x.TokenFingerprint).HasColumnType("character(64)").IsFixedLength(); e.Property(x => x.Status).HasMaxLength(16); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => x.TokenFingerprint).IsUnique(); e.HasOne<MemberDevice>().WithMany().HasForeignKey(x => x.DeviceId); });
        model.Entity<ModerationCase>(e => { e.ToTable("moderation_case", "moderation"); e.HasKey(x => x.ModerationCaseId); e.Property(x => x.ModerationCaseId).HasMaxLength(64); e.Property(x => x.CommunityId).HasMaxLength(64); e.Property(x => x.SourceType).HasMaxLength(32); e.Property(x => x.SourceId).HasMaxLength(64); e.Property(x => x.SubjectMemberId).HasMaxLength(64); e.Property(x => x.ResourceType).HasMaxLength(32); e.Property(x => x.ResourceId).HasMaxLength(64); e.Property(x => x.Priority).HasMaxLength(16); e.Property(x => x.Status).HasMaxLength(24); e.Property(x => x.AssignedTo).HasMaxLength(64); ConfigureVersion(e.Property(x => x.RowVersion)); });
        model.Entity<MemberReport>(e => { e.ToTable("member_report", "social"); e.HasKey(x => x.ReportId); e.Property(x => x.ReportId).HasMaxLength(64); e.Property(x => x.ReporterMemberId).HasMaxLength(64); e.Property(x => x.ReportedMemberId).HasMaxLength(64); e.Property(x => x.ResourceType).HasMaxLength(32); e.Property(x => x.ResourceId).HasMaxLength(64); e.Property(x => x.Category).HasMaxLength(64); e.Property(x => x.Description).HasMaxLength(2000); e.Property(x => x.Status).HasMaxLength(24); ConfigureVersion(e.Property(x => x.RowVersion)); });
        model.Entity<PrivacyRequest>(e => { e.ToTable("privacy_request", "consent"); e.HasKey(x => x.PrivacyRequestId); e.Property(x => x.PrivacyRequestId).HasMaxLength(64); e.Property(x => x.CommunityId).HasMaxLength(64); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasIndex(x => new { x.MemberId, x.CreatedAt }); e.HasIndex(x => new { x.CommunityId, x.Status, x.DueAt }); });
        // The foreign key makes EF insert the request before its tasks in one save.
        model.Entity<PrivacyRequestTask>(e => { e.ToTable("privacy_request_task", "consent"); e.HasKey(x => x.Id); e.Property(x => x.Id).HasColumnName("privacy_request_task_id").UseIdentityByDefaultColumn(); ConfigureVersion(e.Property(x => x.RowVersion)); e.HasOne<PrivacyRequest>().WithMany().HasForeignKey(x => x.PrivacyRequestId); });
        model.Entity<SyncChange>(e => { e.ToTable("sync_change", "ops"); e.HasKey(x => x.SyncSequence); e.Property(x => x.SyncSequence).ValueGeneratedOnAdd(); e.Property(x => x.PayloadJson).HasColumnType("jsonb"); e.HasIndex(x => new { x.MemberScopeId, x.SyncSequence }); });
        model.Entity<IdempotencyRecord>(e => { e.ToTable("idempotency_record", "ops"); e.HasKey(x => new { x.Scope, x.ActorId, x.IdempotencyKey }); e.Property(x => x.RequestHash).HasMaxLength(64).IsFixedLength(); });
        model.Entity<OutboxEvent>(e => { e.ToTable("outbox_event", "ops"); e.HasKey(x => x.OutboxEventId); e.Property(x => x.OutboxEventId).HasMaxLength(64); e.Property(x => x.PayloadJson).HasColumnType("jsonb"); e.HasIndex(x => new { x.PublishedAt, x.OccurredAt }); });

        model.Entity<VenueImage>(e =>
        {
            e.ToTable("venue_image", "event");
            e.HasKey(x => x.VenueImagePk);
            e.Property(x => x.VenueImagePk).UseIdentityAlwaysColumn();
            e.HasIndex(x => x.ImageId).IsUnique();
            ConfigureVersion(e.Property(x => x.RowVersion));
        });

        model.Entity<MemberIdentity>().Property(x => x.ProviderEmailHash).HasColumnType("character(64)").IsFixedLength();
        foreach (var entity in model.Model.GetEntityTypes())
            foreach (var property in entity.GetProperties())
                if (property.GetColumnName() == property.Name) property.SetColumnName(ToSnakeCase(property.Name));
    }

    private static void ConfigureVersion(Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder<long> property) =>
        property.HasColumnType("bigint").HasDefaultValue(1L).IsConcurrencyToken().ValueGeneratedOnAddOrUpdate();


    private static string ToSnakeCase(string value) => string.Concat(value.Select((c, i) => i > 0 && char.IsUpper(c) ? $"_{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()));
}

public static class LocalDevelopmentSeeder
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task SeedAsync(IServiceProvider services, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            if (await db.MemberProfiles.AnyAsync(ct)) return;
            db.MemberProfiles.AddRange(
                new MemberProfile { MemberId = "A123", DisplayName = "Asha Rao", Headline = "Pharmaceutical founder", Sector = "pharmaceutical", Status = "ACTIVE" },
                new MemberProfile { MemberId = "B456", DisplayName = "Ben Lim", Headline = "Cold-chain operator", Sector = "logistics", Status = "ACTIVE" },
                new MemberProfile { MemberId = "D111", DisplayName = "Dana Lee", Headline = "Distribution advisor", Sector = "distribution", Status = "ACTIVE" });
            db.ConsentPolicies.AddRange(
                new ConsentPolicy { PolicyId = "live-mode-v1", PurposeCode = "LIVE_MODE", Version = "1", ContentHash = new string('0', 64), EffectiveFrom = DateTimeOffset.UtcNow.AddYears(-1) },
                new ConsentPolicy { PolicyId = "matching-v1", PurposeCode = "MATCHING", Version = "1", ContentHash = new string('1', 64), EffectiveFrom = DateTimeOffset.UtcNow.AddYears(-1) });
            db.EventRecords.Add(new EventRecord { EventId = "event-001", Name = "OLGA Connect Pilot", StartsAt = DateTimeOffset.UtcNow.AddDays(-1), EndsAt = DateTimeOffset.UtcNow.AddDays(30), LiveModeEnabled = true });
            db.ModerationCases.Add(new ModerationCase { ModerationCaseId = "case-001", CommunityId = "olga", SubjectMemberId = "B456", ResourceType = "PROFILE", ResourceId = "B456" });
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            Gate.Release();
        }
    }
}
