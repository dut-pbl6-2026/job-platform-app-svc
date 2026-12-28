using System.Security.Claims;
using App.Api.Services;
using App.Core.DTOs;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Endpoints;

/// <summary>
/// Recruiter wiki (Confluence-style docs): company-scoped spaces holding a tree of rich-text pages.
/// Only recruiters of the company may read or write; every lookup is scoped to the caller's company.
/// </summary>
public static class DocEndpoints
{
    public const int PageTitleMaxLength = 200;
    public const int BodyMaxLength = 200_000;

    public static WebApplication MapDocEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/docs").WithTags("Docs");

        var spaces = group.MapGroup("/spaces");
        spaces.MapGet("/", ListSpaces);
        spaces.MapPost("/", CreateSpace);
        spaces.MapPut("/{spaceId:guid}", UpdateSpace);
        spaces.MapDelete("/{spaceId:guid}", DeleteSpace);
        spaces.MapGet("/{spaceId:guid}/pages", ListPages);
        spaces.MapPost("/{spaceId:guid}/pages", CreatePage);

        var pages = group.MapGroup("/pages");
        pages.MapGet("/{pageId:guid}", GetPage);
        pages.MapPut("/{pageId:guid}", UpdatePage);
        pages.MapDelete("/{pageId:guid}", DeletePage);
        pages.MapPost("/{pageId:guid}/move", MovePage);
        pages.MapGet("/{pageId:guid}/comments", ListComments);
        pages.MapPost("/{pageId:guid}/comments", CreateComment);

        var comments = group.MapGroup("/comments");
        comments.MapPut("/{commentId:guid}", UpdateComment);
        comments.MapDelete("/{commentId:guid}", DeleteComment);

        return app;
    }

    // ── spaces ───────────────────────────────────────────────────────────────────────────────────

    private static async Task<IResult> ListSpaces(AppDbContext db, HttpContext ctx)
    {
        var (denied, _, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        var spaces = await db.DocSpaces.AsNoTracking()
            .Where(space => space.CompanyId == companyId)
            .OrderBy(space => space.CreatedAt)
            .ThenBy(space => space.Name)
            .Select(space => new DocSpaceDto(
                space.Id,
                space.Name,
                space.Description,
                db.DocPages.Count(page => page.SpaceId == space.Id),
                space.CreatedAt,
                space.UpdatedAt))
            .ToListAsync(ctx.RequestAborted);
        return Results.Ok(spaces);
    }

    private static async Task<IResult> CreateSpace(DocSpaceRequest request, AppDbContext db, HttpContext ctx)
    {
        var (denied, userId, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        var errors = ValidateSpace(request, out var name, out var description);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (await NameTakenAsync(db, companyId, name, exceptId: null, ctx.RequestAborted))
            return DuplicateSpace();

        DocSpace space;
        try
        {
            space = new DocSpace(companyId, name, description, userId, DisplayName(ctx));
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["space"] = [ex.Message] });
        }

        db.DocSpaces.Add(space);
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.Created($"/api/docs/spaces/{space.Id}", ToDto(space, 0));
    }

    private static async Task<IResult> UpdateSpace(
        Guid spaceId, DocSpaceRequest request, AppDbContext db, HttpContext ctx)
    {
        var (denied, _, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        var space = await db.DocSpaces.FirstOrDefaultAsync(
            item => item.Id == spaceId && item.CompanyId == companyId, ctx.RequestAborted);
        if (space is null)
            return Results.NotFound(new { message = "Space not found." });

        var errors = ValidateSpace(request, out var name, out var description);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (await NameTakenAsync(db, companyId, name, space.Id, ctx.RequestAborted))
            return DuplicateSpace();

        try
        {
            space.Update(name, description);
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["space"] = [ex.Message] });
        }

        await db.SaveChangesAsync(ctx.RequestAborted);
        var pageCount = await db.DocPages.CountAsync(page => page.SpaceId == space.Id, ctx.RequestAborted);
        return Results.Ok(ToDto(space, pageCount));
    }

    private static async Task<IResult> DeleteSpace(Guid spaceId, AppDbContext db, HttpContext ctx)
    {
        var (denied, _, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        var space = await db.DocSpaces.FirstOrDefaultAsync(
            item => item.Id == spaceId && item.CompanyId == companyId, ctx.RequestAborted);
        if (space is null)
            return Results.NotFound(new { message = "Space not found." });

        db.DocSpaces.Remove(space);
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.NoContent();
    }

    // ── pages ───────────────────────────────────────────────────────────────────────────────────

    private static async Task<IResult> ListPages(Guid spaceId, AppDbContext db, HttpContext ctx)
    {
        var (denied, _, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        if (!await db.DocSpaces.AnyAsync(space => space.Id == spaceId && space.CompanyId == companyId, ctx.RequestAborted))
            return Results.NotFound(new { message = "Space not found." });

        var pages = await db.DocPages.AsNoTracking()
            .Where(page => page.SpaceId == spaceId && page.CompanyId == companyId)
            .OrderBy(page => page.SortOrder)
            .ThenBy(page => page.CreatedAt)
            .Select(page => new DocPageSummaryDto(
                page.Id,
                page.SpaceId,
                page.ParentId,
                page.Title,
                page.SortOrder,
                page.CreatedAt,
                page.UpdatedAt,
                page.UpdatedByName))
            .ToListAsync(ctx.RequestAborted);
        return Results.Ok(pages);
    }

    private static async Task<IResult> GetPage(Guid pageId, AppDbContext db, HttpContext ctx)
    {
        var (denied, _, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        var page = await db.DocPages.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == pageId && item.CompanyId == companyId, ctx.RequestAborted);
        return page is null
            ? Results.NotFound(new { message = "Page not found." })
            : Results.Ok(ToDto(page));
    }

    private static async Task<IResult> CreatePage(
        Guid spaceId, DocPageCreateRequest request, AppDbContext db, HttpContext ctx)
    {
        var (denied, userId, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        var space = await db.DocSpaces.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == spaceId && item.CompanyId == companyId, ctx.RequestAborted);
        if (space is null)
            return Results.NotFound(new { message = "Space not found." });

        var errors = ValidatePage(request.Title, request.BodyHtml, out var title, out var bodyHtml);
        if (request.ParentId == Guid.Empty)
            errors["parentId"] = ["ParentId cannot be the empty GUID."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (request.ParentId is { } parentId)
        {
            var parentExists = await db.DocPages.AnyAsync(
                page => page.Id == parentId && page.SpaceId == spaceId && page.CompanyId == companyId,
                ctx.RequestAborted);
            if (!parentExists)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["parentId"] = ["The parent page does not exist in this space."],
                });
        }

        var siblings = await db.DocPages
            .Where(page => page.SpaceId == spaceId && page.ParentId == request.ParentId)
            .Select(page => page.SortOrder)
            .ToListAsync(ctx.RequestAborted);
        var nextOrder = siblings.Count == 0 ? 0 : siblings.Max() + 1;

        DocPage page;
        try
        {
            page = new DocPage(
                companyId, spaceId, request.ParentId, title, bodyHtml, nextOrder, userId, DisplayName(ctx));
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["page"] = [ex.Message] });
        }

        db.DocPages.Add(page);
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.Created($"/api/docs/pages/{page.Id}", ToDto(page));
    }

    private static async Task<IResult> UpdatePage(
        Guid pageId, DocPageUpdateRequest request, AppDbContext db, HttpContext ctx)
    {
        var (denied, userId, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        var page = await db.DocPages.FirstOrDefaultAsync(
            item => item.Id == pageId && item.CompanyId == companyId, ctx.RequestAborted);
        if (page is null)
            return Results.NotFound(new { message = "Page not found." });

        var errors = ValidatePage(request.Title, request.BodyHtml, out var title, out var bodyHtml);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        try
        {
            page.Update(title, bodyHtml, userId, DisplayName(ctx));
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["page"] = [ex.Message] });
        }

        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.Ok(ToDto(page));
    }

    private static async Task<IResult> DeletePage(Guid pageId, AppDbContext db, HttpContext ctx)
    {
        var (denied, _, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        var page = await db.DocPages.FirstOrDefaultAsync(
            item => item.Id == pageId && item.CompanyId == companyId, ctx.RequestAborted);
        if (page is null)
            return Results.NotFound(new { message = "Page not found." });

        // Descendants go with the page; the database cascade handles the nested levels.
        db.DocPages.Remove(page);
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> MovePage(
        Guid pageId, DocPageMoveRequest request, AppDbContext db, HttpContext ctx)
    {
        var (denied, userId, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        if (request.SpaceId == Guid.Empty || request.ParentId == Guid.Empty)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["move"] = ["spaceId and parentId cannot be the empty GUID."],
            });
        }
        if (request.Position is < 0)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["position"] = ["Position must be >= 0."],
            });
        }

        var page = await db.DocPages.FirstOrDefaultAsync(
            item => item.Id == pageId && item.CompanyId == companyId, ctx.RequestAborted);
        if (page is null)
            return Results.NotFound(new { message = "Page not found." });

        var targetSpaceId = request.SpaceId ?? page.SpaceId;
        if (targetSpaceId != page.SpaceId
            && !await db.DocSpaces.AnyAsync(
                space => space.Id == targetSpaceId && space.CompanyId == companyId, ctx.RequestAborted))
            return Results.NotFound(new { message = "Space not found." });

        var targetParentId = request.ParentId;
        if (targetParentId is { } parentId)
        {
            if (parentId == page.Id)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["parentId"] = ["A page cannot be its own parent."],
                });
            }

            var parent = await db.DocPages.AsNoTracking()
                .Where(item => item.Id == parentId && item.CompanyId == companyId)
                .Select(item => new { item.SpaceId })
                .FirstOrDefaultAsync(ctx.RequestAborted);
            if (parent is null || parent.SpaceId != targetSpaceId)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["parentId"] = ["The parent page must exist in the target space."],
                });
            }

            if (parentId != page.ParentId || targetSpaceId != page.SpaceId)
            {
                // Walk up from the new parent: the page's own subtree cannot become its ancestor.
                var all = await db.DocPages.AsNoTracking()
                    .Where(item => item.SpaceId == targetSpaceId && item.CompanyId == companyId)
                    .Select(item => new { item.Id, item.ParentId })
                    .ToListAsync(ctx.RequestAborted);
                var parents = all.ToDictionary(item => item.Id, item => item.ParentId);
                Guid? cursor = parentId;
                while (cursor is not null)
                {
                    if (cursor == page.Id)
                    {
                        return Results.ValidationProblem(new Dictionary<string, string[]>
                        {
                            ["parentId"] = ["A page cannot be moved under itself or one of its descendants."],
                        });
                    }
                    cursor = parents.TryGetValue(cursor.Value, out var next) ? next : null;
                }
            }
        }

        var oldSpaceId = page.SpaceId;
        var oldParentId = page.ParentId;
        var sameParent = oldSpaceId == targetSpaceId && oldParentId == targetParentId;

        var oldSiblings = await db.DocPages
            .Where(item => item.CompanyId == companyId
                           && item.SpaceId == oldSpaceId
                           && item.ParentId == oldParentId
                           && item.Id != page.Id)
            .OrderBy(item => item.SortOrder)
            .ThenBy(item => item.CreatedAt)
            .ToListAsync(ctx.RequestAborted);
        var targetSiblings = sameParent
            ? oldSiblings
            : await db.DocPages
                .Where(item => item.CompanyId == companyId
                               && item.SpaceId == targetSpaceId
                               && item.ParentId == targetParentId
                               && item.Id != page.Id)
                .OrderBy(item => item.SortOrder)
                .ThenBy(item => item.CreatedAt)
                .ToListAsync(ctx.RequestAborted);

        var position = Math.Clamp(request.Position ?? targetSiblings.Count, 0, targetSiblings.Count);
        targetSiblings.Insert(position, page);

        for (var index = 0; index < targetSiblings.Count; index++)
        {
            var sibling = targetSiblings[index];
            if (sibling.Id == page.Id)
                page.Move(targetSpaceId, targetParentId, index, userId, DisplayName(ctx));
            else
                sibling.Reorder(index);
        }

        // The old siblings close the gap and stay a contiguous 0..n sequence.
        if (!sameParent)
        {
            for (var index = 0; index < oldSiblings.Count; index++)
                oldSiblings[index].Reorder(index);
        }

        try
        {
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["move"] = [ex.Message] });
        }

        return Results.Ok(ToDto(page));
    }

    // ── comments ────────────────────────────────────────────────────────────────────────────────

    private static async Task<IResult> ListComments(Guid pageId, AppDbContext db, HttpContext ctx)
    {
        var (denied, _, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        if (!await db.DocPages.AnyAsync(
                page => page.Id == pageId && page.CompanyId == companyId, ctx.RequestAborted))
            return Results.NotFound(new { message = "Page not found." });

        var comments = await db.DocComments.AsNoTracking()
            .Where(comment => comment.PageId == pageId && comment.CompanyId == companyId)
            .OrderBy(comment => comment.CreatedAt)
            .Select(comment => ToDto(comment))
            .ToListAsync(ctx.RequestAborted);
        return Results.Ok(comments);
    }

    private static async Task<IResult> CreateComment(
        Guid pageId, DocCommentRequest request, AppDbContext db, HttpContext ctx)
    {
        var (denied, userId, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        if (!await db.DocPages.AnyAsync(
                page => page.Id == pageId && page.CompanyId == companyId, ctx.RequestAborted))
            return Results.NotFound(new { message = "Page not found." });

        var errors = ValidateCommentBody(request.Body, out var body);
        if (request.ParentId == Guid.Empty)
            errors["parentId"] = ["ParentId cannot be the empty GUID."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var isReply = request.ParentId is not null;
        // Anchor text is a plain-text quote from the page, never markup: sanitize it to text before storing.
        var anchorText = RichTextHtmlSanitizer.ToPlainText(request.AnchorText);
        if (!isReply)
        {
            var hasRange = request.AnchorStart is not null || request.AnchorEnd is not null;
            if (!string.IsNullOrEmpty(anchorText) || hasRange)
            {
                if (string.IsNullOrEmpty(anchorText))
                    errors["anchorText"] = ["Anchor text is required for an inline comment."];
                else if (anchorText.Length > DocComment.AnchorTextMaxLength)
                    errors["anchorText"] = [$"Anchor text cannot exceed {DocComment.AnchorTextMaxLength} characters."];
                if (request.AnchorStart is null || request.AnchorEnd is null
                    || request.AnchorStart < 0 || request.AnchorEnd <= request.AnchorStart)
                    errors["anchorStart"] = ["An inline comment needs a valid anchor range."];
            }
        }
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (request.ParentId is { } parentId)
        {
            var parent = await db.DocComments.AsNoTracking()
                .Where(comment => comment.Id == parentId && comment.PageId == pageId && comment.CompanyId == companyId)
                .Select(comment => new { comment.ParentId })
                .FirstOrDefaultAsync(ctx.RequestAborted);
            if (parent is null)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["parentId"] = ["The parent comment does not exist on this page."],
                });
            if (parent.ParentId is not null)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["parentId"] = ["Replies can only be added to a top-level comment."],
                });
        }

        DocComment comment;
        try
        {
            comment = new DocComment(
                companyId,
                pageId,
                request.ParentId,
                userId,
                DisplayName(ctx),
                body,
                string.IsNullOrEmpty(anchorText) ? null : anchorText,
                request.AnchorStart,
                request.AnchorEnd);
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["comment"] = [ex.Message] });
        }

        db.DocComments.Add(comment);
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.Created($"/api/docs/comments/{comment.Id}", ToDto(comment));
    }

    private static async Task<IResult> UpdateComment(
        Guid commentId, DocCommentUpdateRequest request, AppDbContext db, HttpContext ctx)
    {
        var (denied, userId, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        var comment = await db.DocComments.FirstOrDefaultAsync(
            item => item.Id == commentId && item.CompanyId == companyId, ctx.RequestAborted);
        if (comment is null)
            return Results.NotFound(new { message = "Comment not found." });
        if (comment.AuthorId != userId)
            return Results.Json(new { message = "Only the author can edit this comment." }, statusCode: 403);

        var errors = ValidateCommentBody(request.Body, out var body);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        try
        {
            comment.Edit(body);
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["comment"] = [ex.Message] });
        }

        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.Ok(ToDto(comment));
    }

    private static async Task<IResult> DeleteComment(Guid commentId, AppDbContext db, HttpContext ctx)
    {
        var (denied, userId, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return denied;

        var comment = await db.DocComments.FirstOrDefaultAsync(
            item => item.Id == commentId && item.CompanyId == companyId, ctx.RequestAborted);
        if (comment is null)
            return Results.NotFound(new { message = "Comment not found." });
        if (comment.AuthorId != userId)
            return Results.Json(new { message = "Only the author can delete this comment." }, statusCode: 403);

        db.DocComments.Remove(comment);
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.NoContent();
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────

    private static Dictionary<string, string[]> ValidateSpace(DocSpaceRequest request, out string name, out string? description)
    {
        name = request.Name?.Trim() ?? "";
        description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        var errors = new Dictionary<string, string[]>();
        if (name.Length == 0)
            errors["name"] = ["Name is required."];
        else if (name.Length > DocSpace.NameMaxLength)
            errors["name"] = [$"Name cannot exceed {DocSpace.NameMaxLength} characters."];
        if (description?.Length > DocSpace.DescriptionMaxLength)
            errors["description"] = [$"Description cannot exceed {DocSpace.DescriptionMaxLength} characters."];
        return errors;
    }

    private static Dictionary<string, string[]> ValidatePage(string? rawTitle, string? rawBody, out string title, out string bodyHtml)
    {
        title = rawTitle?.Trim() ?? "";
        bodyHtml = RichTextHtmlSanitizer.Sanitize(rawBody);
        var errors = new Dictionary<string, string[]>();
        if (title.Length == 0)
            errors["title"] = ["Title is required."];
        else if (title.Length > PageTitleMaxLength)
            errors["title"] = [$"Title cannot exceed {PageTitleMaxLength} characters."];
        if (rawBody?.Length > BodyMaxLength || bodyHtml.Length > BodyMaxLength)
            errors["bodyHtml"] = [$"Body cannot exceed {BodyMaxLength} characters."];
        return errors;
    }

    private static Dictionary<string, string[]> ValidateCommentBody(string? rawBody, out string body)
    {
        body = RichTextHtmlSanitizer.Sanitize(rawBody);
        var errors = new Dictionary<string, string[]>();
        if (!RichTextHtmlSanitizer.HasText(body))
            errors["body"] = ["Body is required."];
        else if (body.Length > DocComment.BodyMaxLength)
            errors["body"] = [$"Body cannot exceed {DocComment.BodyMaxLength} characters."];
        return errors;
    }

    private static Task<bool> NameTakenAsync(AppDbContext db, Guid companyId, string name, Guid? exceptId, CancellationToken ct)
    {
        var lowered = name.ToLowerInvariant();
        return db.DocSpaces.AnyAsync(
            space => space.CompanyId == companyId
                     && space.Name.ToLower() == lowered
                     && (exceptId == null || space.Id != exceptId),
            ct);
    }

    private static IResult DuplicateSpace() =>
        Results.Conflict(new { message = "A space with this name already exists." });

    private static string? DisplayName(HttpContext ctx) =>
        ctx.User.FindFirst("full_name")?.Value
        ?? ctx.User.FindFirst(ClaimTypes.Name)?.Value
        ?? ctx.User.FindFirst("name")?.Value;

    private static DocSpaceDto ToDto(DocSpace space, int pageCount) =>
        new(space.Id, space.Name, space.Description, pageCount, space.CreatedAt, space.UpdatedAt);

    private static DocPageDto ToDto(DocPage page) =>
        new(
            page.Id,
            page.SpaceId,
            page.ParentId,
            page.Title,
            page.BodyHtml,
            page.SortOrder,
            page.CreatedAt,
            page.UpdatedAt,
            page.CreatedByName,
            page.UpdatedByName);

    private static DocCommentDto ToDto(DocComment comment) =>
        new(
            comment.Id,
            comment.PageId,
            comment.ParentId,
            comment.AuthorId,
            comment.AuthorName,
            comment.Body,
            comment.AnchorText,
            comment.AnchorStart,
            comment.AnchorEnd,
            comment.EditedAt,
            comment.CreatedAt,
            comment.UpdatedAt);
}
