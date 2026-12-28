using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace App.Tests;

/// <summary>Recruiter wiki (spaces, page tree, comments) and candidate invitations to apply.</summary>
public class DocsAndInvitePostgresTests : CollaborationTestBase
{
    private async Task<JsonElement> CreateSpaceAsync(Caller caller, string name = "Sổ tay tuyển dụng")
    {
        return await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, "/api/docs/spaces", caller,
            new { name, description = "Tài liệu nội bộ" });
    }

    private async Task<JsonElement> CreatePageAsync(Caller caller, Guid spaceId, string title, Guid? parentId = null, string? bodyHtml = null)
    {
        return await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"/api/docs/spaces/{spaceId}/pages", caller,
            new { title, parentId, bodyHtml });
    }

    // ── spaces ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Spaces_AreCompanyScoped_AndNamesAreUniquePerCompany()
    {
        var recruiter = Recruiter();
        var created = await CreateSpaceAsync(recruiter);
        var spaceId = created.GetProperty("id").GetGuid();
        Assert.Equal("Sổ tay tuyển dụng", created.GetProperty("name").GetString());
        Assert.Equal(0, created.GetProperty("pageCount").GetInt32());

        // Duplicate names are refused case-insensitively, in the same company only.
        await ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Post, "/api/docs/spaces", recruiter,
            new { name = "SỔ TAY TUYỂN DỤNG" });

        // Another company may use the same name, but neither lists nor edits nor deletes the space.
        var foreign = ForeignRecruiter();
        var second = await CreateSpaceAsync(foreign, "Sổ tay tuyển dụng");
        Assert.NotEqual(spaceId, second.GetProperty("id").GetGuid());
        var foreignList = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, "/api/docs/spaces", foreign);
        Assert.DoesNotContain(foreignList.EnumerateArray(), item => item.GetProperty("id").GetGuid() == spaceId);
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Put, $"/api/docs/spaces/{spaceId}", foreign,
            new { name = "Hijack" });
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Delete, $"/api/docs/spaces/{spaceId}", foreign);
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"/api/docs/spaces/{spaceId}/pages", foreign);

        // Candidates and administrators are refused by the recruiter-only surface.
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Get, "/api/docs/spaces", new Caller(Guid.NewGuid(), "User"));
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, "/api/docs/spaces", Admin, new { name = "Admin" });

        // Validation and updates.
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/docs/spaces", recruiter, new { name = "  " });
        var renamed = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/docs/spaces/{spaceId}", recruiter,
            new { name = "Sổ tay mới", description = "Đã cập nhật" });
        Assert.Equal("Sổ tay mới", renamed.GetProperty("name").GetString());
        Assert.Equal("Đã cập nhật", renamed.GetProperty("description").GetString());

        var listed = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, "/api/docs/spaces", recruiter);
        var mine = listed.EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == spaceId);
        Assert.Equal("Sổ tay mới", mine.GetProperty("name").GetString());

        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"/api/docs/spaces/{spaceId}", recruiter);
        var after = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, "/api/docs/spaces", recruiter);
        Assert.DoesNotContain(after.EnumerateArray(), item => item.GetProperty("id").GetGuid() == spaceId);
    }

    // ── pages ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Pages_FormATree_AreSanitized_AndSupportUpdateAndDeleteCascade()
    {
        var recruiter = Recruiter();
        var spaceId = (await CreateSpaceAsync(recruiter)).GetProperty("id").GetGuid();

        var root = await CreatePageAsync(recruiter, spaceId, "Quy trình tuyển dụng",
            bodyHtml: "<h2>Bước 1</h2><p onclick=\"alert(1)\">Sàng lọc CV</p><script>alert(2)</script><p style=\"color:red\">Liên hệ <a href=\"https://vialo.vn\">Vialo</a></p>");
        var rootId = root.GetProperty("id").GetGuid();
        Assert.Equal("Quy trình tuyển dụng", root.GetProperty("title").GetString());
        Assert.Equal("Trần Thị Lan", root.GetProperty("createdByName").GetString());
        Assert.DoesNotContain("script", root.GetProperty("bodyHtml").GetString()!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", root.GetProperty("bodyHtml").GetString()!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style", root.GetProperty("bodyHtml").GetString()!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("https://vialo.vn", root.GetProperty("bodyHtml").GetString()!);

        var child = await CreatePageAsync(recruiter, spaceId, "Phỏng vấn kỹ thuật", rootId, "<p>Câu hỏi mẫu</p>");
        var childId = child.GetProperty("id").GetGuid();
        Assert.Equal(rootId, child.GetProperty("parentId").GetGuid());

        // A parent must live in the same space, and titles are required.
        var otherSpace = (await CreateSpaceAsync(recruiter, "Không gian khác")).GetProperty("id").GetGuid();
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/docs/spaces/{spaceId}/pages", recruiter,
            new { title = "Sai", parentId = Guid.NewGuid() });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/docs/spaces/{spaceId}/pages", recruiter,
            new { title = "   " });
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"/api/docs/spaces/{Guid.NewGuid()}/pages", recruiter,
            new { title = "Mất" });

        // Listing returns the whole tree flat with parent links; the body is loaded with the page.
        var tree = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/docs/spaces/{spaceId}/pages", recruiter);
        Assert.Equal(2, tree.GetArrayLength());
        Assert.Contains(tree.EnumerateArray(), page => page.GetProperty("id").GetGuid() == childId
                                                      && page.GetProperty("parentId").GetGuid() == rootId);
        Assert.False(tree[0].TryGetProperty("bodyHtml", out _));

        var spaceList = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, "/api/docs/spaces", recruiter);
        Assert.Equal(2, spaceList.EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == spaceId)
            .GetProperty("pageCount").GetInt32());

        // Update, including an empty body (a page may be a stub) and a foreign recruiter.
        var updated = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/docs/pages/{childId}", recruiter,
            new { title = "Phỏng vấn kỹ thuật (mới)", bodyHtml = "<p>Đã cập nhật</p>" });
        Assert.Equal("Phỏng vấn kỹ thuật (mới)", updated.GetProperty("title").GetString());
        Assert.Equal("Trần Thị Lan", updated.GetProperty("updatedByName").GetString());
        var empty = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/docs/pages/{childId}", recruiter,
            new { title = "Phỏng vấn kỹ thuật", bodyHtml = "" });
        Assert.Equal("", empty.GetProperty("bodyHtml").GetString());
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Put, $"/api/docs/pages/{childId}", ForeignRecruiter(),
            new { title = "Hijack" });
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"/api/docs/pages/{childId}", ForeignRecruiter());
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"/api/docs/spaces/{otherSpace}/pages", ForeignRecruiter(),
            new { title = "Hijack" });

        // Deleting the root removes its descendants too.
        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"/api/docs/pages/{rootId}", recruiter);
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"/api/docs/pages/{childId}", recruiter);
        var remaining = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/docs/spaces/{spaceId}/pages", recruiter);
        Assert.Equal(0, remaining.GetArrayLength());
    }

    [Fact]
    public async Task MovingPages_Reorders_Nests_AndRefusesCyclesAndForeignTargets()
    {
        var recruiter = Recruiter();
        var spaceId = (await CreateSpaceAsync(recruiter)).GetProperty("id").GetGuid();
        var a = (await CreatePageAsync(recruiter, spaceId, "A")).GetProperty("id").GetGuid();
        var b = (await CreatePageAsync(recruiter, spaceId, "B")).GetProperty("id").GetGuid();
        var c = (await CreatePageAsync(recruiter, spaceId, "C")).GetProperty("id").GetGuid();
        var child = (await CreatePageAsync(recruiter, spaceId, "A1", a)).GetProperty("id").GetGuid();

        async Task<Guid[]> RootsAsync()
        {
            var list = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/docs/spaces/{spaceId}/pages", recruiter);
            return list.EnumerateArray()
                .Where(p => p.GetProperty("parentId").ValueKind == System.Text.Json.JsonValueKind.Null)
                .OrderBy(p => p.GetProperty("sortOrder").GetInt32())
                .Select(p => p.GetProperty("id").GetGuid())
                .ToArray();
        }

        // Drag C before A: C becomes root index 0 and the other roots close the gap.
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, $"/api/docs/pages/{c}/move", recruiter,
            new { position = 0 });
        Assert.Equal(new[] { c, a, b }, await RootsAsync());

        // Move B under A at the first child position.
        var nested = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, $"/api/docs/pages/{b}/move", recruiter,
            new { parentId = a, position = 0 });
        Assert.Equal(a, nested.GetProperty("parentId").GetGuid());
        Assert.Equal(0, nested.GetProperty("sortOrder").GetInt32());
        Assert.Equal(new[] { c, a }, await RootsAsync());

        // Cycles: A cannot go under its child A1, or under B which is now A's child, or under itself.
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/docs/pages/{a}/move", recruiter,
            new { parentId = child });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/docs/pages/{a}/move", recruiter,
            new { parentId = b });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/docs/pages/{a}/move", recruiter,
            new { parentId = a });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/docs/pages/{a}/move", recruiter,
            new { position = -1 });

        // A parent from another space is refused; a foreign recruiter gets 404.
        var otherSpace = (await CreateSpaceAsync(recruiter, "Kho tri thức")).GetProperty("id").GetGuid();
        var foreignPage = (await CreatePageAsync(recruiter, otherSpace, "Trang khác")).GetProperty("id").GetGuid();
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/docs/pages/{c}/move", recruiter,
            new { spaceId, parentId = foreignPage, position = 0 });
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"/api/docs/pages/{a}/move", ForeignRecruiter(),
            new { position = 0 });

        // Moving across spaces changes the space of the page and keeps the tree valid.
        var moved = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, $"/api/docs/pages/{child}/move", recruiter,
            new { spaceId = otherSpace, parentId = (Guid?)null, position = 0 });
        Assert.Equal(otherSpace, moved.GetProperty("spaceId").GetGuid());
        var otherTree = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/docs/spaces/{otherSpace}/pages", recruiter);
        Assert.Equal(2, otherTree.GetArrayLength());
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"/api/docs/pages/{child}/move", recruiter,
            new { spaceId = Guid.NewGuid(), parentId = (Guid?)null, position = 0 });
    }

    // ── comments ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Comments_SupportPageThreads_InlineAnchors_EditingAndAuthorOnlyDeletes()
    {
        var recruiter = Recruiter();
        var colleague = Recruiter();
        var spaceId = (await CreateSpaceAsync(recruiter)).GetProperty("id").GetGuid();
        var pageId = (await CreatePageAsync(recruiter, spaceId, "Sổ tay",
            bodyHtml: "<p>Chào mừng đến với quy trình tuyển dụng.</p>")).GetProperty("id").GetGuid();
        var url = $"/api/docs/pages/{pageId}/comments";

        var pageComment = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, url, recruiter,
            new { body = "<p>Mọi người đọc <strong>kỹ</strong> nhé @[Trần Thị Lan](00000000-0000-4000-8000-000000000001)</p>" });
        var rootId = pageComment.GetProperty("id").GetGuid();
        Assert.Equal(recruiter.Id, pageComment.GetProperty("authorId").GetGuid());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, pageComment.GetProperty("anchorText").ValueKind);

        var reply = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, url, colleague,
            new { body = "Đã đọc", parentId = rootId, anchorText = "ignored on replies", anchorStart = 0, anchorEnd = 3 });
        var replyId = reply.GetProperty("id").GetGuid();
        Assert.Equal(rootId, reply.GetProperty("parentId").GetGuid());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, reply.GetProperty("anchorText").ValueKind);
        Assert.Equal(colleague.Id, reply.GetProperty("authorId").GetGuid());

        var inline = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, url, colleague,
            new { body = "<p>Cần nêu rõ thời hạn.</p><script>alert(1)</script>", anchorText = "quy trình tuyển dụng", anchorStart = 22, anchorEnd = 43 });
        var inlineId = inline.GetProperty("id").GetGuid();
        Assert.Equal("quy trình tuyển dụng", inline.GetProperty("anchorText").GetString());
        Assert.Equal(22, inline.GetProperty("anchorStart").GetInt32());
        Assert.Equal(43, inline.GetProperty("anchorEnd").GetInt32());
        Assert.DoesNotContain("script", inline.GetProperty("body").GetString()!, StringComparison.OrdinalIgnoreCase);

        // Replies to replies are refused, bad anchors and empty bodies are refused, unknown pages 404.
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, recruiter,
            new { body = "Nested", parentId = replyId });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, recruiter,
            new { body = "Thiếu vùng chọn", anchorText = "quy trình" });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, recruiter,
            new { body = "Vùng chọn ngược", anchorText = "quy trình", anchorStart = 10, anchorEnd = 5 });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, recruiter, new { body = "<script>x</script>" });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, recruiter, new { body = "x", parentId = Guid.NewGuid() });
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"/api/docs/pages/{Guid.NewGuid()}/comments", recruiter,
            new { body = "x", parentId = rootId });
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"/api/docs/pages/{Guid.NewGuid()}/comments", recruiter);

        var all = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, url, recruiter);
        Assert.Equal(3, all.GetArrayLength());
        Assert.Contains(all.EnumerateArray(), c => c.GetProperty("id").GetGuid() == inlineId
                                                   && c.GetProperty("anchorText").GetString() == "quy trình tuyển dụng");

        // Only the author can edit or delete; editing stamps editedAt.
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Put, $"/api/docs/comments/{inlineId}", recruiter,
            new { body = "Sửa hộ" });
        var edited = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/docs/comments/{inlineId}", colleague,
            new { body = "<p>Cần nêu rõ thời hạn 2 tuần.</p>" });
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, edited.GetProperty("editedAt").ValueKind);
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Delete, $"/api/docs/comments/{inlineId}", recruiter);
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Put, $"/api/docs/comments/{inlineId}", ForeignRecruiter(),
            new { body = "Hijack" });
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, url, ForeignRecruiter());

        // Deleting a root removes its replies; deleting the page removes all comments.
        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"/api/docs/comments/{rootId}", recruiter);
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Delete, $"/api/docs/comments/{replyId}", recruiter);
        var left = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, url, recruiter);
        Assert.Single(left.EnumerateArray());
        Assert.Equal(inlineId, left[0].GetProperty("id").GetGuid());

        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"/api/docs/pages/{pageId}", recruiter);
        var count = await WithDbAsync(db => db.DocComments.CountAsync(c => c.PageId == pageId));
        Assert.Equal(0, count);

        // Deleting a space removes its pages and their comments too.
        var secondSpace = (await CreateSpaceAsync(recruiter, "Khác")).GetProperty("id").GetGuid();
        var page2 = (await CreatePageAsync(recruiter, secondSpace, "Trang")).GetProperty("id").GetGuid();
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"/api/docs/pages/{page2}/comments", recruiter,
            new { body = "Bình luận" });
        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"/api/docs/spaces/{secondSpace}", recruiter);
        Assert.Equal(0, await WithDbAsync(db => db.DocComments.CountAsync(c => c.PageId == page2)));
    }

    // ── notes sanitization ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Notes_SanitizeRichTextOnCreateAndUpdate()
    {
        var application = await SeedApplicationAsync();
        var url = $"/api/applications/{application.Id}/notes";
        var payload =
            "<p>QA note</p><img src=x onerror=\"window.__xss=21\"><script>window.__xss=22</script>" +
            "<a href=\"java&#x73;cript:window.__xss=23\">j</a><hr><p/onmouseover=\"window.__xss=24\">hover</p>";

        var created = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, url, CompanyOwner,
            new { body = payload, visibility = "Team" });
        var noteId = created.GetProperty("id").GetGuid();
        var body = created.GetProperty("body").GetString()!;
        Assert.Contains("<p>QA note</p>", body);
        Assert.Contains("<hr>", body);
        Assert.Contains("<p>hover</p>", body);
        Assert.DoesNotContain("script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onmouseover", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", body, StringComparison.OrdinalIgnoreCase);

        // Empty or script-only notes are refused instead of storing an empty body.
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, CompanyOwner,
            new { body = "<script>alert(1)</script>", visibility = "Team" });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, CompanyOwner,
            new { body = "   ", visibility = "Team" });

        var updated = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"{url}/{noteId}", CompanyOwner,
            new { body = "<p>Edited</p><script>alert(1)</script><a href=\"javascript:alert(1)\">x</a>" });
        var editedBody = updated.GetProperty("body").GetString()!;
        Assert.StartsWith("<p>Edited</p>", editedBody);
        Assert.DoesNotContain("script", editedBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript", editedBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CommentAnchorText_IsSanitizedAsPlainText()
    {
        var recruiter = Recruiter();
        var spaceId = (await CreateSpaceAsync(recruiter)).GetProperty("id").GetGuid();
        var pageId = (await CreatePageAsync(recruiter, spaceId, "Sổ tay",
            bodyHtml: "<p>Đoạn văn cần xem lại trong quy trình.</p>")).GetProperty("id").GetGuid();
        var url = $"/api/docs/pages/{pageId}/comments";

        var created = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, url, recruiter,
            new { body = "Cần xem lại đoạn này.", anchorText = "<img src=x onerror=\"alert(1)\"> Đoạn văn <b>cần xem</b>", anchorStart = 0, anchorEnd = 5 });
        Assert.Equal("Đoạn văn cần xem", created.GetProperty("anchorText").GetString());

        // Markup-only anchor text is refused instead of storing a raw payload.
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, recruiter,
            new { body = "Trích dẫn rỗng sau làm sạch", anchorText = "<script>alert(1)</script>", anchorStart = 0, anchorEnd = 3 });
    }

    // ── email templates sanitization ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task EmailTemplates_SanitizeRichTextBodyOnCreateAndUpdate()
    {
        var recruiter = Recruiter();
        var created = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, "/api/email-templates", recruiter,
            new
            {
                name = "Mẫu an toàn",
                subject = "Chào ứng viên",
                body = "<p>Xin chào</p><script>alert(1)</script><img src=x onerror=\"alert(2)\">" +
                       "<a href=\"java&#x73;cript:alert(3)\">x</a><p/onmouseover=\"alert(4)\">hover</p><hr>",
            });
        var id = created.GetProperty("id").GetGuid();
        var body = created.GetProperty("body").GetString()!;
        Assert.Contains("<p>Xin chào</p>", body);
        Assert.Contains("<p>hover</p>", body);
        Assert.Contains("<hr>", body);
        Assert.DoesNotContain("script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onmouseover", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", body, StringComparison.OrdinalIgnoreCase);

        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/email-templates", recruiter,
            new { name = "Mẫu rỗng", subject = "Chào", body = "<script>alert(1)</script>" });

        var updated = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/email-templates/{id}", recruiter,
            new { name = "Mẫu an toàn", subject = "Chào ứng viên", body = "<p>Cập nhật</p><svg onload=\"alert(1)\"></svg>" });
        Assert.Equal("<p>Cập nhật</p>", updated.GetProperty("body").GetString());
    }

    // ── candidate invites ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CandidateInvite_SendsRichEmailThroughNotif_WithPlaceholdersAndStableKey()
    {
        var recruiter = Recruiter();
        var jobId = Guid.NewGuid();
        var url = $"/api/jobs/{jobId}/candidate-invites";
        var body = new
        {
            email = "ung.vien@example.test",
            name = "Lê Văn Bình",
            subject = "Mời ứng tuyển vị trí {{job_title}}",
            message = "Chào {{candidate_name}}, hãy ứng tuyển {{job_title}}.",
            messageHtml = "<p>Chào <strong>{{candidate_name}}</strong>,</p><p onclick=\"x\">Hãy ứng tuyển <em>{{job_title}}</em>.</p><script>bad()</script>",
        };

        var first = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, url, recruiter, body, "invite-1");
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, url, recruiter, body, "invite-1");
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, url, recruiter, body, "invite-2");

        Assert.True(first.GetProperty("sent").GetBoolean());
        Assert.Equal("ung.vien@example.test", first.GetProperty("recipient").GetString());
        var sent = Factory.Notif.Sent.ToArray();
        var invites = sent.Where(mail => mail.GetProperty("idempotencyKey").GetString()!.StartsWith("candidate-invite-")).ToArray();
        Assert.Equal(3, invites.Length);
        Assert.Equal(invites[0].GetProperty("idempotencyKey").GetString(), invites[1].GetProperty("idempotencyKey").GetString());
        Assert.NotEqual(invites[0].GetProperty("idempotencyKey").GetString(), invites[2].GetProperty("idempotencyKey").GetString());
        var mail = invites[0];
        Assert.Equal("ung.vien@example.test", mail.GetProperty("to").GetString());
        Assert.Equal("Mời ứng tuyển vị trí Senior .NET Developer", mail.GetProperty("subject").GetString());
        Assert.Equal(TestJobCompany.CompanyId, mail.GetProperty("companyId").GetGuid());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, mail.GetProperty("applicationId").ValueKind);
        var html = mail.GetProperty("html").GetString()!;
        Assert.Contains("Lê Văn Bình", html);
        Assert.Contains("Senior .NET Developer", html);
        Assert.Contains("<em>Senior .NET Developer</em>", html);
        Assert.Contains($"/jobs/{jobId}", html);
        Assert.DoesNotContain("script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", html, StringComparison.OrdinalIgnoreCase);
        var text = mail.GetProperty("text").GetString()!;
        Assert.Contains("Chào Lê Văn Bình", text);
        Assert.Contains($"/jobs/{jobId}", text);

        // Unhappy paths: bad email, missing fields, too-long subject, non-recruiter, foreign/unlinked.
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, recruiter,
            new { email = "not-an-email", subject = "Hi", message = "Hello" });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, recruiter,
            new { email = "a@example.test", subject = " ", message = "Hello" });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, recruiter,
            new { email = "a@example.test", subject = "Hi", message = " " });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, recruiter,
            new { email = "a@example.test", subject = new string('s', 201), message = "Hello" });
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, url, new Caller(Guid.NewGuid(), "User"),
            new { email = "a@example.test", subject = "Hi", message = "Hello" });
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, url, Admin,
            new { email = "a@example.test", subject = "Hi", message = "Hello" });

        // Another company's job is reported as not found.
        var foreign = ForeignRecruiter();
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, url, foreign,
            new { email = "a@example.test", subject = "Hi", message = "Hello" });
    }
}
