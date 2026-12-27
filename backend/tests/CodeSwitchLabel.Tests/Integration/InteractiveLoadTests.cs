using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CodeSwitchLabel.Tests.Infrastructure;
using Npgsql;

namespace CodeSwitchLabel.Tests.Integration;

public sealed partial class InteractiveLoadTests(ITestOutputHelper output)
{
    [Fact(Explicit = true)]
    public Task InteractiveBursts() => RunAsync(false);

    [Fact(Explicit = true)]
    public Task ReviewBursts() => RunAsync(true);

    [Fact(Explicit = true)]
    public Task WorkflowBursts() => RunAsync(false, workflows: true);

    [Fact(Explicit = true)]
    public Task CoordinationBursts() => RunAsync(true, coordination: true);

    [Fact(Explicit = true)]
    public Task PasswordBurst() => RunAsync(false, workflows: true, passwordOnly: true);

    [Fact(Explicit = true)]
    public Task RemainingBursts() => RunAsync(true, workflows: true, remaining: true);

    [Fact(Explicit = true)]
    public Task AssignmentBursts() => RunAsync(false, assignmentsOnly: true);

    [Fact(Explicit = true)]
    public Task MergeBursts() => RunAsync(false, workflows: true, mergesOnly: true);

    private async Task RunAsync(bool reviewOnly, bool workflows = false, bool coordination = false, bool passwordOnly = false,
        bool remaining = false, bool assignmentsOnly = false, bool mergesOnly = false)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new DatabaseFixture
        {
            DisableExternalWorkers = true,
            ConfigureLoadServices = remaining ? ConfigureProviders : null
        };
        await fixture.InitializeAsync();
        await RecordingLoadTests.SeedAsync(fixture, ct, reviewOnly || workflows);
        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync(ct);
        await using var seed = new NpgsqlCommand("""
            INSERT INTO app_user(role_id,full_name,email,password_hash)
            SELECT role_id,role_name||n,role_name||n||'@example.invalid','disabled'
            FROM role CROSS JOIN generate_series(1,500) n WHERE role_name IN ('admin','reviewer','task_manager') ORDER BY role_id,n;
            UPDATE app_user SET password_hash=(SELECT password_hash FROM app_user WHERE email='speaker1@codeswitchlabel.local')
            WHERE email LIKE 'bench%@example.invalid';
            INSERT INTO user_domain(user_id,domain)
            SELECT user_id,'ItTechnology' FROM app_user WHERE email LIKE 'reviewer%@example.invalid';
            INSERT INTO speaker_profile(user_id,birth_year)
            SELECT user_id,1995 FROM app_user WHERE email LIKE 'bench%@example.invalid';
            INSERT INTO user_consent(user_id,version,document_key,document_name)
            SELECT user_id,'v1','test/consent.pdf','consent.pdf' FROM app_user WHERE email LIKE 'bench%@example.invalid';
            INSERT INTO dataset(dataset_name,version) VALUES ('Benchmark','v1');
            INSERT INTO source_video(youtube_url,submitted_by,status) VALUES ('https://example.invalid/video',1,'failed');
            INSERT INTO import_batch(imported_by,file_name,batch_name) VALUES(1,'test.csv','Benchmark');
            INSERT INTO free_batch(name,created_by,domain) VALUES('Test',1,'ItTechnology');
            INSERT INTO background_job(submitted_by,file_name,file_key)
            SELECT user_id,'test.csv','test.csv' FROM app_user
            WHERE email LIKE 'task_manager%@example.invalid' ORDER BY user_id;
            INSERT INTO task(created_by,task_type,domain,target_qty)
            SELECT 1,kind::task_type,'ItTechnology',1
            FROM unnest(ARRAY['recording','review','contribution','video','review']) WITH ORDINALITY AS k(kind,pos)
            CROSS JOIN generate_series(1,500) n ORDER BY pos,n;
            UPDATE task SET write_until=now()+interval '1 day', review_until=now()+interval '2 days' WHERE task_type='contribution';
            UPDATE task SET contribution_task_id=task_id-1000 WHERE task_id>2000;
            INSERT INTO task_assignment(task_id,user_id,target_qty)
            SELECT n+offset_id,user_id,1 FROM (
                SELECT user_id,row_number() OVER (ORDER BY user_id) n FROM app_user WHERE email LIKE 'reviewer%@example.invalid'
            ) u CROSS JOIN unnest(ARRAY[500,1500,2000]) offset_id;
            INSERT INTO task_assignment(task_id,user_id,target_qty)
            SELECT row_number() OVER (ORDER BY user_id),user_id,1 FROM app_user WHERE email LIKE 'bench%@example.invalid';
            INSERT INTO task_script(task_id,script_id,assignee_user_id)
            SELECT task_id,'s_011'||lpad((50000+task_id)::text,6,'0'),user_id FROM task_assignment WHERE task_id<=500;
            UPDATE recording SET status='pending_review' WHERE script_id BETWEEN 's_011000001' AND 's_011000100';
            INSERT INTO task_recording(task_id,recording_id)
            SELECT a.task_id+500,r.recording_id FROM task_assignment a JOIN recording r ON r.speaker_id=a.user_id
            WHERE a.task_id<=500 AND r.status='pending_review';
            ANALYZE;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var first = (long)(await new NpgsqlCommand("SELECT user_id FROM app_user WHERE email='bench1@example.invalid'", db).ExecuteScalarAsync(ct))!;
        var firstReviewer = (long)(await new NpgsqlCommand("SELECT user_id FROM app_user WHERE email='reviewer1@example.invalid'", db).ExecuteScalarAsync(ct))!;
        long other = 0, manager = 0;
        var now = DateTimeOffset.UtcNow;
        async Task PrepareWritesAsync()
        {
            await using var setup = new NpgsqlCommand("""
                INSERT INTO wave(wave_name,domain,target_qty,created_by)
                SELECT 'Capacity test '||n,'ItTechnology',100,1 FROM generate_series(1,1000) n;
                INSERT INTO task(created_by,task_type,domain,target_qty)
                SELECT 1,(CASE WHEN n <= 500 THEN 'contribution' ELSE 'recording' END)::task_type,'ItTechnology',1
                FROM generate_series(1,1500) n;
                INSERT INTO dataset(dataset_name,version)
                SELECT 'Draft '||n,'v1' FROM generate_series(1,500) n;
                BEGIN;
                SET LOCAL session_replication_role = replica;
                INSERT INTO script(script_id,cs_content,vi_content,domain,created_by,word_count,en_word_count,status)
                SELECT 's_112'||lpad(n::text,6,'0'),'[vi]Kiểm tra [en]test [vi]mã '||n,'[vi]Kiểm tra mã '||n,
                       'ItTechnology',1,5,1,(CASE WHEN n<=1000 THEN 'pending_validation' ELSE 'validated' END)::script_status
                FROM generate_series(1,2500) n;
                INSERT INTO script_lookup(script_id) SELECT script_id FROM script WHERE script_id LIKE 's_112%';
                COMMIT;
                INSERT INTO app_user(role_id,full_name,email,password_hash)
                SELECT role_id,'Target '||n,'target'||n||'@example.invalid','disabled'
                FROM role CROSS JOIN generate_series(1,500) n WHERE role_name='speaker';
                """, db) { CommandTimeout = 120 };
            await setup.ExecuteNonQueryAsync(ct);
            await using var scope = fixture.ApiServices.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
            await new ScriptRepository(context).BackfillLookupAsync(ct);
            other = (long)(await new NpgsqlCommand("SELECT user_id FROM app_user WHERE email='target1@example.invalid'", db).ExecuteScalarAsync(ct))!;
            manager = (long)(await new NpgsqlCommand("SELECT user_id FROM app_user WHERE email='task_manager1@example.invalid'", db).ExecuteScalarAsync(ct))!;
        }
        var users = new Dictionary<string, string[]>();
        foreach (var role in new[] { "bench", "reviewer", "task_manager", "admin" })
        {
            users[role] = new string[500];
            for (int i = 0; i < 500; i++)
                users[role][i] = await fixture.GetAccessTokenAsync($"{role}{i+1}@example.invalid");
        }
        if (reviewOnly)
        {
            // Three independent in-progress videos per reviewer, one for each editing mode.
            await using var videos = new NpgsqlCommand("""
                INSERT INTO source_video(youtube_url,submitted_by,status,duration_sec,audio_key,claimed_by,
                                         transcript_assigned_to,labels_assigned_to)
                SELECT 'https://example.invalid/clip/'||n,1,
                       (CASE WHEN n<=500 THEN 'transcript_in_review'
                             WHEN n<=1000 THEN 'label_in_review' ELSE 'combined_in_review' END)::source_video_status,
                       3,'audio/'||n,u.user_id,u.user_id,u.user_id
                FROM generate_series(1,1500) n JOIN app_user u
                  ON u.email='reviewer'||((n-1)%500+1)||'@example.invalid' ORDER BY n;
                INSERT INTO task_video(task_id,source_video_id,reviewer_user_id,labels_reviewer_user_id,status)
                SELECT 1501+(source_video_id-2)%500,source_video_id,claimed_by,claimed_by,'in_review'
                FROM source_video WHERE source_video_id>1;
                INSERT INTO source_segment(source_video_id,position,start_sec,end_sec,text)
                SELECT source_video_id,1,0,3,'Xin chào' FROM source_video WHERE source_video_id>1 ORDER BY source_video_id;
                ANALYZE;
                """, db);
            await videos.ExecuteNonQueryAsync(ct);
        }
        if (coordination)
        {
            await PrepareWritesAsync();
            await using var stages = new NpgsqlCommand("""
                UPDATE task SET coordination_stage='Contribution', write_until=now()-interval '1 hour',
                    review_until=now()+interval '2 days', deadline=now()+interval '2 days'
                WHERE task_id BETWEEN 1001 AND 1500;
                INSERT INTO script_queue(script_id,stage)
                SELECT script_id,'text_review' FROM script WHERE script_id BETWEEN 's_112000001' AND 's_112000500'
                ON CONFLICT DO NOTHING;
                UPDATE task SET wave_id=task_id-3499 WHERE task_id BETWEEN 3501 AND 4000;
                ANALYZE;
                """, db);
            await stages.ExecuteNonQueryAsync(ct);
        }
        if (workflows)
        {
            await PrepareWritesAsync();
            await using var workflowsSeed = new NpgsqlCommand("""
                BEGIN;
                SET LOCAL session_replication_role = replica;
                INSERT INTO recording(recording_id,script_id,speaker_id,sentence_variant,cloud_link,duration_sec,status)
                SELECT 'r_'||v||'_011'||lpad((1000+n)::text,6,'0')||'_u'||user_id,
                       's_011'||lpad((1000+n)::text,6,'0'),user_id,
                       (CASE v WHEN 'cs' THEN 'code_switching' ELSE 'pure_vietnamese' END)::sentence_variant,
                       'test/'||n||v,3,'approved'
                FROM generate_series(1,500) n CROSS JOIN unnest(ARRAY['cs','vi']) v
                JOIN app_user ON true WHERE email='bench'||n||'@example.invalid';
                INSERT INTO recording(recording_id,script_id,speaker_id,sentence_variant,cloud_link,duration_sec,status)
                SELECT 'r_'||v||'_011'||lpad((2000+n)::text,6,'0')||'_u'||user_id,
                       's_011'||lpad((2000+n)::text,6,'0'),user_id,
                       (CASE v WHEN 'cs' THEN 'code_switching' ELSE 'pure_vietnamese' END)::sentence_variant,
                       'discard/'||n||v,3,'pending_review'
                FROM generate_series(1,500) n CROSS JOIN unnest(ARRAY['cs','vi']) v
                JOIN app_user ON true WHERE email='bench'||n||'@example.invalid';
                INSERT INTO recording_pair_index SELECT * FROM recording_pair_source WHERE script_id>'s_011001000';
                INSERT INTO dataset_recording(dataset_id,recording_id)
                SELECT substr(script_id,6)::int-999,recording_id FROM recording WHERE status='approved';
                UPDATE dataset SET recording_count=2 WHERE dataset_id>1;
                INSERT INTO script_proposal(script_id,proposer_id,kind,proposed_cs_content,proposed_vi_content)
                SELECT 's_112'||lpad((1000+n)::text,6,'0'),user_id,'edit','[vi]Cần [en]test','[vi]Cần thử'
                FROM generate_series(1,500) n JOIN app_user ON email='bench'||n||'@example.invalid' ORDER BY n;
                INSERT INTO source_video(youtube_url,submitted_by,status)
                SELECT 'https://example.invalid/retry/'||n,1,'failed' FROM generate_series(1,500) n;
                INSERT INTO source_video(youtube_url,submitted_by,status,audio_key,duration_sec)
                SELECT 'https://example.invalid/assign/'||n,1,'ready_for_transcript_review','audio/'||n,3
                FROM generate_series(1,500) n;
                INSERT INTO import_batch(imported_by,file_name,batch_name)
                SELECT 1,'batch.json','Batch '||n FROM generate_series(1,1000) n;
                INSERT INTO script_queue(script_id,stage)
                SELECT script_id,'text_review' FROM script WHERE script_id BETWEEN 's_112000001' AND 's_112001000';
                UPDATE script SET import_batch_id=substr(script_id,6)::int-499
                WHERE script_id BETWEEN 's_112000501' AND 's_112001000';
                UPDATE script SET import_batch_id=substr(script_id,6)::int-8999
                WHERE script_id BETWEEN 's_011009501' AND 's_011010000';
                UPDATE import_batch SET script_count=1 WHERE batch_id>1;
                INSERT INTO free_batch(name,domain,created_by)
                SELECT 'Group '||n,'ItTechnology',1 FROM generate_series(1,1000) n;
                INSERT INTO wave(wave_name,domain,target_qty,created_by)
                SELECT 'Source '||n,'ItTechnology',1,1 FROM generate_series(1,2500) n;
                UPDATE script SET wave_id=substr(script_id,6)::int-9999
                WHERE script_id BETWEEN 's_011011001' AND 's_011013000';
                INSERT INTO free_batch(name,domain,created_by)
                SELECT 'Fill '||n,'ItTechnology',1 FROM generate_series(1,500) n;
                INSERT INTO free_batch_script(free_batch_id,script_id)
                SELECT n+1001,'s_011'||lpad((15000+n)::text,6,'0') FROM generate_series(1,500) n;
                INSERT INTO free_batch_script(free_batch_id,script_id)
                SELECT n+1,'s_011'||lpad((7000+n)::text,6,'0') FROM generate_series(1,1000) n;
                COMMIT;
                ANALYZE;
                """, db);
            await workflowsSeed.ExecuteNonQueryAsync(ct);
        }
        var failures = new List<string>();
        if (remaining) await PrepareRemainingAsync(db, ct);
        var scenarios = mergesOnly ? "admin waves/merge POST\nadmin admin/recording-batches/merge POST" :
            assignmentsOnly ? AssignmentCases : remaining ? Remaining : passwordOnly ? "bench me/password PUT" :
            coordination ? Coordination : workflows ? Workflows : reviewOnly ? Review : Matrix + "\n" + Writes;
        foreach (var line in scenarios.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line == "setup")
            {
                await PrepareWritesAsync();
                continue;
            }
            var parts = line.Split(' ');
            var tokens = users[parts[0]];
            var method = parts.Length > 2 ? new HttpMethod(parts[2]) : HttpMethod.Get;
            async Task<(int status, double ms)> Send(int i)
            {
                var n = i + 1;
                var path = parts[1].Replace("{user}", (first+i).ToString())
                    .Replace("{fill}", (3001+n).ToString())
                    .Replace("{pending}", $"r_cs_011{2000+n:D6}_u{first+i}")
                    .Replace("{clip}", (1+n).ToString()).Replace("{segment}", n.ToString())
                    .Replace("{label}", (501+n).ToString()).Replace("{combined}", (1001+n).ToString())
                    .Replace("{other}", (other+i).ToString()).Replace("{wave}", (1+n).ToString())
                    .Replace("{deleteWave}", (501+n).ToString()).Replace("{draft}", (1+n).ToString())
                    .Replace("{newTask}", (2500+n).ToString()).Replace("{spare}", (3000+n).ToString())
                    .Replace("{deleteTask}", (3500+n).ToString()).Replace("{draftScript}", $"s_112{n:D6}")
                    .Replace("{deleteScript}", $"s_112{500+n:D6}").Replace("{inactive}", $"s_112{1000+n:D6}")
                    .Replace("{item}", $"s_112{1500+n:D6}")
                    .Replace("{reviewer}", (firstReviewer+i).ToString())
                    .Replace("{n}", n.ToString()).Replace("{review}", (500+n).ToString())
                    .Replace("{contribution}", (1000+n).ToString()).Replace("{video}", (1500+n).ToString())
                    .Replace("{text}", (2000+n).ToString()).Replace("{script}", $"s_011{50000+n:D6}")
                    .Replace("{rec}", $"r_cs_011{(i < 5 ? 100 : i / 5):D6}_u{first+i}");
                using var request = new HttpRequestMessage(method, "/api/"+path);
                if (method != HttpMethod.Get)
                {
                    var name = $"Updated {i} {Guid.NewGuid():N}";
                    object TaskSpec(string taskType) => new
                    {
                        taskType, description = name, domain = "ItTechnology", targetQty = 1,
                        startDate = DateOnly.FromDateTime(now.UtcDateTime), deadline = now.AddDays(4)
                    };
                    request.Content = parts[1] switch
                    {
                        "tasks/{n}/reserve" => JsonContent.Create(new { scriptIds = new[] { $"s_112{1500+n:D6}" }, requestId = name }),
                        "tasks/{contribution}/advance" => JsonContent.Create(new { expectedStage = "Contribution", version = 0, requestId = name }),
                        "tasks/{contribution}/children" => JsonContent.Create(new
                        {
                            kind = "Supplement", deadline = now.AddDays(1), requestId = name,
                            assignments = new[] { new { userId = first+i, targetQty = 1 } }
                        }),
                        "tasks/{review}/text-items" => JsonContent.Create(new { userId = firstReviewer+i, count = 1 }),
                        "reviewer/source-videos/{clip}/approve-transcript" => null,
                        "recordings" => new MultipartFormDataContent
                        {
                            { new ByteArrayContent(new byte[2048]) { Headers = { ContentType = new MediaTypeHeaderValue("audio/webm") } }, "Audio", "test.webm" },
                            { new StringContent($"s_011{50000+n:D6}"), "ScriptId" },
                            { new StringContent("CodeSwitching"), "SentenceVariant" },
                            { new StringContent(n.ToString()), "TaskId" }
                        },
                        "source-videos/upload" => new MultipartFormDataContent
                        {
                            { new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes($"ID3abcdefghijk{n:D4}")), "File", $"sample-{n}.mp3" }
                        },
                        "auth/consent" => new MultipartFormDataContent
                        {
                            { new StringContent("v1"), "Version" }, { new StringContent(Signature), "SignatureDataUrl" },
                            { new ByteArrayContent("%PDF-1.7\n% test consent document\n%%EOF"u8.ToArray())
                                { Headers = { ContentType = new MediaTypeHeaderValue("application/pdf") } }, "document", "consent.pdf" }
                        },
                        "me/consent" => JsonContent.Create(new { consentAccepted = true, consentVersion = "v1", signatureDataUrl = Signature }),
                        "scripts/import/jobs" => new MultipartFormDataContent
                        {
                            { new StringContent("ItTechnology"), "Domain" },
                            { new StringContent($"Câu thử nghiệm {n}"), "File", $"bench{n}.txt" }
                        },
                        "datasets/{draft}/release" => JsonContent.Create(new { fileFormat = "Json" }),
                        "datasets/{draft}/archive" or "admin/source-videos/{clip}/retry" or
                        "speaker/tasks/{n}/scripts/{script}/skip" or "speaker/scripts/{script}/skip?taskId={n}" => null,
                        "tasks/recording-review" => JsonContent.Create(new { recording = TaskSpec("Recording"), review = TaskSpec("Review") }),
                        "tasks/contribution-review" => JsonContent.Create(new { contribution = TaskSpec("Contribution"), review = TaskSpec("Review") }),
                        "admin/recording-batches/{fill}/fill-from-free-batches" =>
                            JsonContent.Create(new { freeBatchIds = new[] { 1001+n } }),
                        "admin/recording-batches/{wave}/fill?count=1" => null,
                        "waves/from-domain-pool" => JsonContent.Create(new { waveName = name, domain = "ItTechnology", count = 1 }),
                        "waves/{wave}/recording-task?autoFill=false" => JsonContent.Create(TaskSpec("Recording")),
                        "waves/merge" or "admin/recording-batches/merge" => JsonContent.Create(new
                        {
                            waveName = name, domain = "ItTechnology",
                            waveIds = parts[1] == "waves/merge" ? new[] { 1001+n,1501+n } : new[] { 2001+n,2501+n }
                        }),
                        "admin/source-videos/{label}/reviewer" => JsonContent.Create(new { reviewerId = firstReviewer+i, stage = "Transcript" }),
                        "admin/config/system.contact_email" => JsonContent.Create(new { value = "bench@example.invalid" }),
                        "scripts/{draftScript}/review" => JsonContent.Create(new { action = "Accepted" }),
                        "scripts/import/batches/{draft}/validate" => null,
                        "tasks/{video}/videos" => JsonContent.Create(new
                        {
                            videos = new[] { new { sourceVideoId = 501+n, reviewerUserId = firstReviewer+i } }
                        }),
                        "reviewer/proposals/{n}/draft" => JsonContent.Create(new
                        {
                            csContent = $"[vi]Kiểm tra [en]test [vi]lần {n}.", viContent = $"[vi]Kiểm tra lần {n}."
                        }),
                        "reviewer/proposals/{n}/resolve" => JsonContent.Create(new { decision = "Rejected", comment = "Not applicable" }),
                        "speaker/scripts/{item}/proposals" => JsonContent.Create(new
                        {
                            kind = "Edit", proposedCsContent = $"[vi]Tôi [en]test [vi]mã {n}.",
                            proposedViContent = $"[vi]Tôi thử mã {n}."
                        }),
                        "scripts/import/batches/merge" => JsonContent.Create(new { batchIds = new[] { n+1,n+501 }, batchName = name }),
                        "admin/free-batches/merge" => JsonContent.Create(new { batchIds = new[] { n+1,n+501 }, name }),
                        "recordings/{rec}/reject-audio" or "recordings/{pending}/discard-pair" =>
                            JsonContent.Create(new { rejectionReasonCodes = new[] { "background_noise" }, comment = name }),
                        "me/speaker-profile" => JsonContent.Create(new { birthYear = 1996, province = "Hanoi" }),
                        "speaker/tasks/{n}/scripts/{script}/pronunciation-flag" => JsonContent.Create(true),
                        "recordings/{rec}/reviews" => JsonContent.Create(new
                        {
                            decision = "Approved", expectedRound = 1, checklistVersion = "1",
                            checklistResults = new { transcript_match = true, language_tags = true, audio_qc = true,
                                speech_clarity = true, background_noise = true, pronunciation = true }
                        }),
                        "admin/jobs" => JsonContent.Create(new { kind = "report" }),
                        "datasets" => JsonContent.Create(new { datasetName = name, version = "v1" }),
                        "waves" => JsonContent.Create(new { waveName = name, domain = "ItTechnology" }),
                        "users/{reviewer}/domains" => JsonContent.Create(new { domains = new[] { "ItTechnology" } }),
                        "me" or "users/{user}" => JsonContent.Create(new { fullName = name }),
                        "source-videos" => JsonContent.Create(new { youtubeUrl = $"https://youtu.be/bench{n:D6}" }),
                        "reviewer/source-videos/{clip}/segments/{segment}/progress" =>
                            JsonContent.Create(new { stage = "Transcript", completed = true }),
                        "reviewer/source-videos/{clip}/segments" or "reviewer/source-videos/{combined}/review" =>
                            JsonContent.Create(new { segments = new[] { new { position = 1, startSec = 0, endSec = 3, text = "Xin chào", language = "vi" } } }),
                        "reviewer/source-videos/{label}/labels" =>
                            JsonContent.Create(new { segments = new[] { new { position = 1, language = "vi" } } }),
                        "speaker/scripts/submit" or "speaker/scripts/contribute" or "scripts/contribute" =>
                            JsonContent.Create(new
                            {
                                type = "contribution", domain = "ItTechnology",
                                csContent = $"[vi]Tôi cần [en]meeting [vi]gấp {name}.",
                                viContent = $"[vi]Tôi cần cuộc họp gấp {name}.",
                                alignment = new[] { new { source = "meeting", target = "cuộc họp", relation = "semantic_equivalent" } }
                            }),
                        "auth/login" => JsonContent.Create(new { email = $"bench{n}@example.invalid", password = "Codeswitch@2026" }),
                        "auth/register-speaker" => JsonContent.Create(new { email = $"new{n}@example.invalid", password = "Lab@Load2026", fullName = name }),
                        "me/password" => JsonContent.Create(new { currentPassword = "Codeswitch@2026", newPassword = "Lab@Load2026" }),
                        "users" => JsonContent.Create(new { fullName = name, email = $"member{n}@example.invalid", role = "Speaker" }),
                        "users/{other}/role" => JsonContent.Create(new { role = "Reviewer" }),
                        "waves/{wave}" => JsonContent.Create(new { waveName = name }),
                        "waves/{wave}/assign" => JsonContent.Create(new { assignedToUserId = manager+i }),
                        "tasks" => JsonContent.Create(new { description = name, taskType = "Contribution", domain = "ItTechnology", targetQty = 1, startDate = DateOnly.FromDateTime(now.UtcDateTime), deadline = now.AddDays(3) }),
                        "tasks/{newTask}" => JsonContent.Create(new { description = name }),
                        "tasks/{newTask}/assign" => JsonContent.Create(new { userIds = new[] { first+i } }),
                        "tasks/{newTask}/assignments" => JsonContent.Create(new { assignments = new[] { new { userId = first+i, targetQty = 1 } } }),
                        "tasks/{newTask}/wave" => JsonContent.Create(new { waveId = n+1 }),
                        "tasks/{newTask}/contribution-schedule" => JsonContent.Create(new
                        {
                            writeUntil = now.AddDays(1), reviewUntil = now.AddDays(2)
                        }),
                        "tasks/{n}/recording-schedule" => JsonContent.Create(new
                        {
                            recordingUntil = now.AddDays(1), reviewUntil = now.AddDays(2),
                            retakeUntil = now.AddDays(3), finalReviewUntil = now.AddDays(4), reserveUntil = now.AddDays(5)
                        }),
                        "tasks/{spare}/items" => JsonContent.Create(new { ids = new[] { $"s_112{1500+n:D6}" } }),
                        "admin/free-batches" => JsonContent.Create(new { name, scriptIds = new[] { $"s_112{2000+n:D6}" }, domain = "ItTechnology" }),
                        "scripts" => JsonContent.Create(new
                        {
                            csContent = $"[vi]Tôi cần [en]meeting [vi]gấp {n}.",
                            viContent = $"[vi]Tôi cần cuộc họp gấp {n}.", domain = "ItTechnology",
                            alignment = new[] { new { source = "meeting", target = "cuộc họp", relation = "semantic_equivalent" } }
                        }),
                        "scripts/{draftScript}" => JsonContent.Create(new
                        {
                            csContent = $"[vi]Tôi cần [en]test [vi]lại mã {n} {method.Method}.",
                            viContent = $"[vi]Tôi cần kiểm tra lại mã {n} {method.Method}.", domain = "ItTechnology"
                        }),
                        "speaker/rounds/{wave}/register" or "users/{other}/lock" or "users/{other}/unlock" or
                        "users/{other}/reset-password" or "tasks/{spare}/cancel" or "scripts/{inactive}/deactivate" or
                        "scripts/{inactive}/reactivate" => null,
                        _ when method == HttpMethod.Delete => null,
                        _ when remaining => RemainingContent(parts[1], n, first + i),
                        _ => throw new InvalidOperationException(line)
                    };
                }

                if (path is not ("auth/login" or "auth/register-speaker"))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens[i]);
                var start = Stopwatch.GetTimestamp();
                try
                {
                    using var response = await fixture.Client.SendAsync(request, ct);
                    var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (response.IsSuccessStatusCode && (path == "scripts/import" || path.EndsWith("/validate", StringComparison.Ordinal)))
                    {
                        var validation = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
                        if (validation.GetProperty(path == "scripts/import" ? "imported" : "acceptedCount").GetInt32() != 1)
                            return (-1, elapsed);
                    }
                    return ((int)response.StatusCode, elapsed);
                }
                catch (Exception) when (!ct.IsCancellationRequested) { return (0, Stopwatch.GetElapsedTime(start).TotalMilliseconds); }
            }
            if (method == HttpMethod.Get && !remaining)
            {
                var warm = await Send(0);
                if (warm.status is < 200 or >= 300)
                {
                    output.WriteLine($"INVALID {line} {warm.status}");
                    failures.Add(line);
                    continue;
                }
                await Task.WhenAll(Enumerable.Range(0, 16).Select(Send));
            }
            var samples = await Task.WhenAll(Enumerable.Range(0, 500).Select(Send));
            var times = samples.Select(s => s.ms).Order().ToArray();
            var errors = samples.Count(s => s.status is < 200 or >= 300);
            var codes = string.Join(",", samples.GroupBy(s => s.status).Select(g => $"{g.Key}:{g.Count()}"));
            output.WriteLine($"BURST {line} p95={times[474]:F1} p99={times[494]:F1} errors={errors} codes={codes}");
            if (errors > 0 || times[474] >= 300) failures.Add(line);
        }
        Assert.Empty(failures);
    }

    private const string Signature =
        "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/l3sAAAAASUVORK5CYII=";

    private const string AssignmentCases = """
        bench speaker/progress
        bench speaker/tasks/{n}/scripts
        reviewer reviewer/tasks/{review}
        reviewer reviewer/tasks/{review}/recordings
        admin tasks/{n}
        admin tasks/{n}/coordination
        admin tasks/{n}/recording-schedule
        admin tasks/{contribution}/contribution-schedule
        setup
        admin tasks/{newTask}/assign POST
        admin tasks/{newTask}/assignments PUT
        admin tasks/{newTask}/assign/{user} DELETE
        """;

    private const string Coordination = """
        admin tasks/{n}/reserve POST
        admin tasks/{contribution}/advance POST
        admin tasks/{contribution}/children POST
        admin tasks/{review}/text-items POST
        admin waves/{wave}/tasks/{deleteTask} DELETE
        reviewer reviewer/source-videos/{clip}/approve-transcript POST
        bench source-videos/upload POST
        bench recordings POST
        """;

    private const string Workflows = """
        bench speaker/rounds/{wave}/register POST
        bench speaker/rounds/{wave}/registration DELETE
        admin admin/source-videos/{clip}/retry POST
        admin tasks/{video}/videos PUT
        admin admin/source-videos/{label}/reviewer PUT
        admin admin/config/system.contact_email PUT
        admin scripts/{draftScript}/review POST
        admin scripts/import/batches/{draft}/validate POST
        reviewer reviewer/proposals/{n}/draft PUT
        reviewer reviewer/proposals/{n}/resolve POST
        bench speaker/scripts/{item}/proposals POST
        bench speaker/tasks/{n}/scripts/{script}/skip POST
        bench speaker/scripts/{script}/skip?taskId={n} POST
        admin datasets/{draft}/release POST
        admin datasets/{draft}/archive POST
        admin scripts/import/jobs POST
        admin scripts/import/batches/merge POST
        admin admin/free-batches/merge POST
        reviewer recordings/{rec}/reject-audio POST
        admin recordings/{pending}/discard-pair POST
        bench auth/consent POST
        bench me/consent POST
        admin admin/recording-batches/{fill}/fill-from-free-batches POST
        admin waves/merge POST
        admin admin/recording-batches/merge POST
        admin admin/recording-batches/{wave}/fill?count=1 POST
        admin waves/from-domain-pool POST
        admin waves/{wave}/recording-task?autoFill=false POST
        admin tasks/contribution-review POST
        admin tasks/recording-review POST
        bench me/password PUT
        """;

    private const string Review = """
        reviewer reviewer/progress
        reviewer reviewer/tasks
        reviewer reviewer/proposals
        bench speaker/proposals/history
        reviewer reviewer/source-videos/{clip}/segments/{segment}/progress PATCH
        reviewer reviewer/source-videos/{clip}/segments PUT
        reviewer reviewer/source-videos/{label}/labels PUT
        reviewer reviewer/source-videos/{combined}/review PUT
        bench source-videos POST
        bench speaker/scripts/submit POST
        bench speaker/scripts/contribute POST
        bench scripts/contribute POST
        """;

    private const string Writes = """
        setup
        bench speaker/rounds/{wave}/register POST
        bench speaker/rounds/{wave}/registration DELETE
        admin waves/{wave} PATCH
        admin waves/{wave}/assign POST
        admin tasks POST
        admin tasks/{newTask} PATCH
        admin tasks/{newTask}/assign POST
        admin tasks/{newTask}/assignments PUT
        admin tasks/{newTask}/assign/{user} DELETE
        admin tasks/{newTask}/contribution-schedule PUT
        admin tasks/{newTask}/wave PATCH
        admin tasks/{n}/recording-schedule PUT
        admin tasks/{spare}/items POST
        admin tasks/{spare}/items/{item} DELETE
        admin tasks/{spare}/cancel POST
        admin tasks/{deleteTask} DELETE
        admin waves/{deleteWave} DELETE
        admin datasets/{draft} DELETE
        admin admin/free-batches POST
        admin scripts POST
        admin scripts/{draftScript} PUT
        admin scripts/{deleteScript} DELETE
        admin scripts/{inactive}/deactivate POST
        admin scripts/{inactive}/reactivate POST
        admin users/{other}/lock POST
        admin users/{other}/unlock POST
        admin users/{other}/role PUT
        bench auth/login POST
        bench auth/register-speaker POST
        admin users POST
        admin users/{other}/reset-password POST
        bench me/password PUT
        """;

    private const string Matrix = """
        bench auth/me
        bench config
        bench config/topics
        bench config/review.rounds_required
        bench consent
        bench consent/v1
        bench rejection-reasons
        bench script-error-reasons
        bench me/consent
        bench me/speaker-profile
        bench recordings/{rec}
        bench recordings/{rec}/audio-url
        bench recordings/{rec}/reviews
        bench speaker/rounds/current
        bench speaker/rounds/upcoming
        bench speaker/rounds/1/leaderboard
        bench speaker/recordings/rejected
        bench speaker/recordings/history
        bench speaker/contributions/history
        bench speaker/proposals/history
        bench speaker/progress
        bench speaker/stats
        bench speaker/scripts/next
        bench me PATCH
        reviewer me/domains
        reviewer reviewer/review-checklist
        reviewer reviewer/tasks
        reviewer reviewer/progress
        reviewer reviewer/stats/totals
        reviewer reviewer/stats/reject-reasons
        reviewer reviewer/stats/top-rejected-sentences
        reviewer reviewer/stats/top-rejected-speakers
        reviewer reviewer/history/recordings
        reviewer reviewer/history/contributions
        reviewer reviewer/contributions
        reviewer reviewer/pending-items
        reviewer reviewer/proposals
        reviewer reviewer/source-videos/checklist
        reviewer reviewer/source-videos/next
        reviewer reviewer/scripts/next
        reviewer reviewer/recordings/next
        task_manager users/{user}
        task_manager users/{user}/domains
        task_manager tasks
        task_manager tasks/recording-review/minimum-reviewers
        task_manager tasks/assignable-videos
        task_manager tasks/by-assignee
        task_manager task-manager/source-videos
        task_manager task-manager/text-queue/stats
        task_manager task-manager/overview
        task_manager waves
        task_manager waves/1
        task_manager waves/1/scripts
        admin waves/1/dashboard
        task_manager task-manager/waves/1/scripts
        task_manager scripts/s_011000001
        task_manager scripts/import/jobs
        task_manager scripts/import/batches
        task_manager free-batches
        task_manager free-batches/contribution-pool?domain=ItTechnology
        task_manager free-batches/task-pools
        admin datasets
        task_manager users
        task_manager users/speakers
        task_manager tasks/assignable-users?taskType=recording
        admin admin/jobs?kind=report
        admin admin/consent-documents
        admin admin/source-video-quality
        admin admin/source-videos
        admin admin/recording-batches
        admin admin/recording-batches/1
        admin admin/recording-batches/1/scripts
        admin llm/configs
        admin llm/usage
        admin recordings/{rec}/ai-review
        admin admin/statistics/reviewers
        admin admin/statistics/rejection-reasons
        admin admin/statistics/waves
        admin ai-review/pending
        admin admin/recordings
        admin admin/recordings/filters
        admin admin/recordings/summary
        admin admin/dashboard
        admin admin/statistics/speakers
        task_manager scripts
        task_manager free-batches/domain-pools
        task_manager free-batches/domain-pools/ItTechnology/scripts
        task_manager waves/available-scripts?domain=ItTechnology
        bench me/consent/document
        bench speaker/tasks/{n}/scripts
        reviewer reviewer/tasks/{review}
        reviewer reviewer/tasks/{review}/recordings
        reviewer reviewer/tasks/{text}/contributions
        reviewer reviewer/recordings/{rec}
        admin tasks/{n}
        admin tasks/{n}/coordination
        admin tasks/{n}/recording-schedule
        admin tasks/{contribution}/contribution-schedule
        admin tasks/{video}/videos
        admin task-manager/source-videos/1
        admin source-videos/1
        admin datasets/1
        admin admin/users/{user}/consent/document
        task_manager scripts/import/jobs/{n}
        task_manager scripts/import/batches/1
        task_manager scripts/import/batches/1/scripts
        task_manager free-batches/1
        task_manager free-batches/1/scripts
        admin free-batches/task-pools/{contribution}/scripts
        bench me/speaker-profile PUT
        bench speaker/tasks/{n}/scripts/{script}/pronunciation-flag PUT
        reviewer recordings/{rec}/reviews POST
        admin admin/jobs POST
        admin datasets POST
        admin waves POST
        admin users/{user} PATCH
        admin users/{reviewer}/domains PUT
        """;
}
