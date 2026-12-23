using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Olga.Core.Infrastructure;
using Olga.Core.Worker;

namespace Olga.Core.Tests;

public sealed class SciPublicationTests
{
    private static readonly SciScoringCompleted Completed = new("job", "owner", 1, 201, "sci-v2", "SCI_GLOBAL_V2");

    // Provision a disposable PostgreSQL database from the full setup for this test.
    [SciDatabaseFact]
    public async Task Concurrent_completions_and_a_late_older_job_publish_only_once()
    {
        var cs = Environment.GetEnvironmentVariable("OLGA_SCI_TEST_POSTGRES")!;
        await using var source = NpgsqlDataSource.Create(cs);
        await using var guard = source.CreateCommand("SELECT current_database()");
        Assert.True(await guard.ExecuteScalarAsync() is string name && name.EndsWith("_test", StringComparison.Ordinal));
        var owner = $"mem_{Guid.NewGuid():N}";
        await using var setup = source.CreateCommand("""
            INSERT INTO iam.member(member_id,community_id) VALUES (@owner,'olga');
            INSERT INTO core.venture(venture_id,owner_member_id,name) VALUES (@owner,@owner,'SCI test');
            INSERT INTO nlp.venture_intent_set(intent_set_id,venture_pk,owner_member_id,intent_version,raw_text,
                structured_intent_json,valid_until,status,tag_fingerprint,previewed_at)
            SELECT @owner,venture_pk,@owner,1,'test','{}',now()+interval '1 day','ACTIVE',repeat('a',64),now()
            FROM core.venture WHERE venture_id=@owner;
            INSERT INTO social.sci_member_state(state_id,owner_member_id,primary_venture_pk,primary_intent_set_pk,
                projection_status,current_projection_version)
            SELECT @owner,@owner,venture_pk,venture_intent_set_pk,'RECALCULATING',1
            FROM nlp.venture_intent_set WHERE intent_set_id=@owner;
            INSERT INTO social.contact_record(contact_record_id,owner_member_id,label_ciphertext,source_type,expires_at)
            VALUES (@owner,@owner,decode('01','hex'),'MANUAL',now()+interval '1 day');
            INSERT INTO social.contact_link(link_id,owner_member_id,contact_record_pk)
            SELECT @owner,@owner,contact_record_pk FROM social.contact_record WHERE contact_record_id=@owner;
            INSERT INTO nlp.sci_scoring_job(job_id,owner_member_id,venture_pk,trigger_type,dedupe_key,status,processed_count,scored_count)
            SELECT @owner || n::text,@owner,venture_pk,'OWNER_INTENT_READY',@owner || n::text,'SUCCEEDED',
                   CASE WHEN n=3 THEN 2 ELSE 1 END,CASE WHEN n=3 THEN 2 ELSE 1 END
            FROM core.venture CROSS JOIN generate_series(1,3) n WHERE venture_id=@owner ORDER BY n;
            SELECT venture_pk FROM core.venture WHERE venture_id=@owner
            """);
        setup.Parameters.AddWithValue("owner", owner);
        var venture = Assert.IsType<long>(await setup.ExecuteScalarAsync());
        // The last job deliberately lacks one history row. Even writes performed
        // before detecting the mismatch must roll back.
        await using var stage = source.CreateCommand("""
            SELECT count(*) FROM nlp.sci_scoring_job j
            JOIN social.sci_member_state s ON s.owner_member_id=j.owner_member_id
            JOIN social.contact_link l ON l.owner_member_id=j.owner_member_id
            CROSS JOIN nlp.sci_scoring_config c
            CROSS JOIN LATERAL nlp.apply_sci_link_score_v2(j.job_id,l.contact_link_pk,j.venture_pk,
                s.primary_intent_set_pk,NULL::bigint,c.scoring_config_id,
                CASE WHEN j.job_id=@owner || '2' THEN 1.0 ELSE 0.0 END,0.5,c.estimated_recency,true,
                '{}'::jsonb,'test','test',c.scorer_version,j.job_id,now(),false) result
            WHERE j.owner_member_id=@owner AND c.scoring_config_id='SCI_GLOBAL_V2' AND NOT result.promoted
            """);
        stage.Parameters.AddWithValue("owner", owner);
        Assert.Equal(3L, Assert.IsType<long>(await stage.ExecuteScalarAsync()));
        await using var before = source.CreateCommand("SELECT count(*) FROM nlp.sci_link_score WHERE owner_member_id=@owner");
        before.Parameters.AddWithValue("owner", owner);
        Assert.Equal(0L, Assert.IsType<long>(await before.ExecuteScalarAsync()));
        var options = new DbContextOptionsBuilder<CoreDbContext>().UseNpgsql(source).Options;
        async Task Deliver(int job, string delivery)
        {
            await using var db = new CoreDbContext(options);
            await new SciScoreProjectionHandler(db).HandleCompletionAsync(owner + delivery,
                Completed with { JobId = owner + job, OwnerMemberId = owner, VenturePk = venture, ProcessedCount = job == 3 ? 2 : 1 },
                CancellationToken.None);
        }

        await Task.WhenAll(Deliver(2, "a"), Deliver(2, "b"));
        await Deliver(1, "late");
        await Deliver(2, "a");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Deliver(3, "incomplete"));
        Assert.Equal("SCI_PUBLICATION_HISTORY_MISMATCH", error.Message);
        await using var verify = source.CreateCommand("""
            SELECT s.projection_status='READY' AND j.job_id=@owner || '2' AND j.published_at IS NOT NULL
              AND (SELECT count(*) FROM nlp.sci_link_score_history WHERE owner_member_id=@owner AND promoted_to_current)=1
              AND EXISTS (SELECT 1 FROM nlp.sci_link_score_history h
                  JOIN nlp.sci_link_score c ON c.contact_link_pk=h.contact_link_pk AND c.cause_event_id=h.cause_event_id
                  JOIN social.sci_contact_projection p ON p.contact_link_pk=h.contact_link_pk
                  WHERE h.cause_event_id=j.job_id AND h.promoted_to_current AND c.match_score=h.match_score
                    AND p.match_score=h.match_score AND p.band=h.band)
              AND (SELECT count(*) FROM ops.sync_change WHERE member_scope_id=@owner AND resource_type='SCI_EVENT')=1
              AND (SELECT count(*) FROM nlp.sci_scoring_job WHERE owner_member_id=@owner AND published_at IS NOT NULL)=1
            FROM social.sci_member_state s JOIN nlp.sci_scoring_job j ON j.sci_scoring_job_pk=s.published_job_pk
            WHERE s.owner_member_id=@owner
            """);
        verify.Parameters.AddWithValue("owner", owner);
        Assert.True(await verify.ExecuteScalarAsync() is true);
    }

    [Theory]
    [InlineData(201, 201, 0, 0, 0, true)]
    [InlineData(201, 200, 1, 0, 1, true)]
    [InlineData(201, 0, 201, 0, 201, true)]
    [InlineData(201, null, 0, 0, 0, true)]
    [InlineData(200, 200, 0, 0, 0, false)]
    [InlineData(201, 200, 0, 0, 0, false)]
    [InlineData(201, 200, 1, 1, 1, false)]
    [InlineData(201, 200, 1, 0, 0, false)]
    public void Publication_requires_complete_accounting(int visited, int? scored, int skipped,
        int failed, int skippedLinks, bool expected) =>
        Assert.Equal(expected, Completed.MatchesJobCounts(visited, scored, skipped, failed, skippedLinks));

    [Fact]
    public void Zero_contacts_is_a_valid_completion() =>
        Assert.True((Completed with { ProcessedCount = 0 }).MatchesJobCounts(0, 0, 0, 0, 0));

    [Fact]
    public void Completion_requires_a_matching_owner_and_scorer()
    {
        var envelope = new IntegrationEventEnvelope("evt", SciScoringCompleted.EventType, "SCI_MEMBER",
            "owner", DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(Completed));
        Assert.True(SciScoringCompleted.TryParse(envelope, out var parsed));
        Assert.Equal(Completed, parsed);
        Assert.False(SciScoringCompleted.TryParse(envelope with { AggregateId = "other" }, out _));
        Assert.False(SciScoringCompleted.TryParse(envelope with
        {
            Data = JsonSerializer.SerializeToElement(Completed with { ScorerVersion = "" })
        }, out _));
        Assert.False(SciScoringCompleted.TryParse(envelope with { Data = JsonSerializer.SerializeToElement(new { }) }, out _));
    }
}

public sealed class SciDatabaseFactAttribute : FactAttribute
{
    public SciDatabaseFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OLGA_SCI_TEST_POSTGRES")))
            Skip = "Provide a disposable full-setup PostgreSQL database ending in _test.";
    }
}
