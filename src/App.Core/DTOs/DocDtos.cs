namespace App.Core.DTOs;

/// <summary>A wiki space of the caller's company, with how many pages it holds.</summary>
public record DocSpaceDto(
    Guid Id,
    string Name,
    string? Description,
    int PageCount,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record DocSpaceRequest(string Name, string? Description = null);

/// <summary>One node of the page tree; the body is loaded only for the open page.</summary>
public record DocPageSummaryDto(
    Guid Id,
    Guid SpaceId,
    Guid? ParentId,
    string Title,
    int SortOrder,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string? UpdatedByName);

public record DocPageDto(
    Guid Id,
    Guid SpaceId,
    Guid? ParentId,
    string Title,
    string BodyHtml,
    int SortOrder,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string? CreatedByName,
    string? UpdatedByName);

public record DocPageCreateRequest(string Title, Guid? ParentId = null, string? BodyHtml = null);

public record DocPageUpdateRequest(string Title, string? BodyHtml = null);

/// <summary>
/// Moves a page in the tree. <c>Position</c> is the 0-based index among the target siblings (clamped
/// to the end); <c>SpaceId</c> null keeps the current space and <c>ParentId</c> null makes it a root page.
/// </summary>
public record DocPageMoveRequest(Guid? SpaceId = null, Guid? ParentId = null, int? Position = null);

/// <summary>
/// One comment of a page. <c>AnchorText</c> plus <c>AnchorStart</c>/<c>AnchorEnd</c> (offsets in the
/// page's plain text) mark an inline comment; a comment without them is a page comment. Replies have
/// <c>ParentId</c> and no anchor.
/// </summary>
public record DocCommentDto(
    Guid Id,
    Guid PageId,
    Guid? ParentId,
    Guid AuthorId,
    string? AuthorName,
    string Body,
    string? AnchorText,
    int? AnchorStart,
    int? AnchorEnd,
    DateTime? EditedAt,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record DocCommentRequest(
    string Body,
    Guid? ParentId = null,
    string? AnchorText = null,
    int? AnchorStart = null,
    int? AnchorEnd = null);

public record DocCommentUpdateRequest(string Body);
