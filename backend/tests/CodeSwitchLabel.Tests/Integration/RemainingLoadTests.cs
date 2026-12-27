using System.Net.Http.Json;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using CodeSwitchLabel.Services.Reviews;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CodeSwitchLabel.Tests.Integration;

public sealed partial class InteractiveLoadTests
{
    private const string Remaining = """
        bench auth/google POST
        admin admin/source-corpus/export
        admin admin/source-videos/1/export
        admin admin/users/{user}/consent.pdf
        admin admin/jobs/{n}/download
        admin datasets/{draft}/release POST
        admin datasets/{draft}/download
        admin datasets/export POST
        admin llm/configs PUT
        admin llm/configs/11223344-1111-2222-3333-112233445566/key PUT
        admin llm/test POST
        admin llm/test-all POST
        admin llm/models POST
        admin admin/source-video-quality/evaluate POST
        admin scripts/auto-label POST
        reviewer reviewer/source-videos/{label}/suggest-labels POST
        reviewer reviewer/source-videos/{label}/approve POST
        reviewer reviewer/source-videos/{combined}/approve-combined POST
        admin recordings/{rec}/ai-review POST
        admin recordings/{rec}/ai-review-pair POST
        admin ai-review/run?limit=1 POST
        admin scripts/import POST
        admin waves/import POST
        admin admin/domains POST
        admin admin/domains/Education PUT
        admin admin/domains/DailyLife DELETE
        admin admin/consent-documents POST
        """;

    private static void ConfigureProviders(IServiceCollection services)
    {
        services.PostConfigure<GoogleAuthOptions>(o => o.ClientId = "fixture");
        services.AddSingleton<ValidateGoogleCredential>((email, _) =>
            Task.FromResult(new Google.Apis.Auth.GoogleJsonWebSignature.Payload
            {
                Email = email, EmailVerified = true, Subject = email
            }));
        services.AddSingleton<IAsrClient>(new LocalAsr());
        services.AddSingleton(sp => new LlmTransport(new HttpClient(new LocalProvider()),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<LlmTransport>>(),
            sp.GetRequiredService<NpgsqlDataSource>()));
    }

    private sealed class LocalAsr : IAsrClient
    {
        public bool IsConfigured => true;
        public Task<AsrResult> TranscribeAsync(byte[] audio, string fileName, CancellationToken ct = default) =>
            Task.FromResult(new AsrResult("Xin test mã", "fixture"));
    }

    private sealed class LocalProvider : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    data = new[] { new { id = "fixture" } },
                    choices = new[] { new { message = new { content = """
                        {"cs_tagged":"[vi]Xin [en]test [vi]mã","alignment":[{"source":"test","target":"thử","relation":"semantic_equivalent"}],"tagged_segments":[{"tagged":"[vi]Xin chào","alignment":[]}]}
                        """ } } }
                })
            });
    }

    private static async Task PrepareRemainingAsync(NpgsqlConnection db, CancellationToken ct)
    {
        await using var seed = new NpgsqlCommand("""
            BEGIN;
            SET LOCAL session_replication_role = replica;
            UPDATE system_config SET config_value='true' WHERE config_key='ai_review.enabled';
            UPDATE system_config SET config_value='admin@example.invalid' WHERE config_key='system.contact_email';
            UPDATE recording SET qc_metrics='{"passed":true}' WHERE status='pending_review';
            INSERT INTO review(recording_id,reviewer_id,review_round,decision)
            SELECT recording_id,user_id,n,(CASE n WHEN 1 THEN 'approved' ELSE 'rejected' END)::review_decision
            FROM recording CROSS JOIN generate_series(1,2) n
            JOIN app_user ON email='reviewer'||n||'@example.invalid' WHERE recording.status='pending_review';
            UPDATE user_consent SET signature_key='consent-signatures/test.png' WHERE version='v1';
            INSERT INTO user_consent_signature(user_id,version,accepted_at,signature_key,profile_snapshot)
            SELECT user_id,version,accepted_at,signature_key,jsonb_build_object('fullName',full_name,'email',email)
            FROM user_consent JOIN app_user USING(user_id) WHERE email LIKE 'bench%@example.invalid';
            UPDATE background_job SET kind='report',request='{}',status='Completed',submitted_by=u.user_id
            FROM app_user u WHERE u.email='admin'||job_id||'@example.invalid';
            UPDATE source_video SET transcript_reviewed_by=1,transcript_reviewed_at=now()
            WHERE source_video_id BETWEEN 502 AND 1001;
            UPDATE source_video SET status='approved',approved_at=now(),audio_key='fixture',duration_sec=3,
                transcript_reviewed_by=1,transcript_reviewed_at=now(),labels_reviewed_by=1,labels_reviewed_at=now()
            WHERE source_video_id=1;
            INSERT INTO source_segment(source_video_id,position,start_sec,end_sec,text,clip_key)
            VALUES (1,1,0,3,'Xin chào','test.wav');
            UPDATE source_segment SET language='vi',tagged_text='[vi]Xin chào';
            COMMIT;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
    }

    private static HttpContent? RemainingContent(string route, int n, long user)
    {
        var entry = new LlmEntry(Guid.Parse("11223344-1111-2222-3333-112233445566"), "Fixture",
            "Custom", "https://provider.invalid/v1", "fixture", "initial", 10, true, "fixture");
        return route switch
        {
            "auth/google" => JsonContent.Create(new { credential = $"bench{n}@example.invalid" }),
            "datasets/export" => JsonContent.Create(new { recordingIds = new[] {
                $"r_cs_011{1000+n:D6}_u{user}", $"r_vi_011{1000+n:D6}_u{user}" } }),
            "admin/source-video-quality/evaluate" => JsonContent.Create(new
            {
                examples = new[] { new { text = "Xin chào", goldTaggedText = "[vi]Xin chào", secondReviewerTaggedText = "[vi]Xin chào" } }
            }),
            "llm/configs" => JsonContent.Create(new LlmSave(0, [entry])),
            "llm/configs/11223344-1111-2222-3333-112233445566/key" => JsonContent.Create(new { version = 1, apiKey = "fixture2" }),
            "llm/test" or "llm/models" => JsonContent.Create(entry),
            "llm/test-all" => JsonContent.Create(new[] { entry }),
            "scripts/auto-label" => JsonContent.Create(new { csRaw = "Xin test mã", viRaw = "Xin thử mã" }),
            "reviewer/source-videos/{combined}/approve-combined" => JsonContent.Create(new
            {
                checklistVersion = SourceVideoQualityChecklist.CurrentVersion,
                checklistResults = SourceVideoQualityChecklist.Items.ToDictionary(x => x.Id, _ => true)
            }),
            "scripts/import" => new MultipartFormDataContent
            {
                { new StringContent($$"""
                    [{"id":"row-{{n}}","domain":"ItTechnology",
                      "cs_transcript":"[vi]Em nên [en]scan [vi]tài liệu mã {{n}} này.",
                      "vi_equivalent":"[vi]Em nên quét tài liệu mã {{n}} này.",
                      "alignment":[{"source":"scan","source_lang":"en","target":"quét","target_lang":"vi","relation":"semantic_equivalent"}]}]
                    """), "File", $"input{n}.json" }
            },
            "waves/import" => new MultipartFormDataContent
            {
                { new StringContent("ItTechnology"), "Domain" },
                { new StringContent($"Wave {n}"), "WaveName" },
                { new StringContent($"Tôi cần test mã {n}.\nTôi cần thử mã {n}."), "File", $"input{n}.txt" }
            },
            "admin/domains" => JsonContent.Create(new { name = $"Fixture {n} topic" }),
            "admin/domains/Education" => JsonContent.Create(new { name = $"Renamed {n} topic" }),
            "admin/consent-documents" => JsonContent.Create(new { version = $"fixture{n}", title = "Fixture", body = "Consent test" }),
            "recordings/{rec}/ai-review" or "recordings/{rec}/ai-review-pair" or "ai-review/run?limit=1" or
                "reviewer/source-videos/{label}/suggest-labels" or "reviewer/source-videos/{label}/approve" => null,
            _ => throw new InvalidOperationException(route)
        };
    }
}

