using App.Api.Services;
using App.Core.DTOs;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Endpoints;

public static partial class CollaborationEndpoints
{
    private static void MapTeamEndpoints(IEndpointRouteBuilder app)
    {
        var jobs = app.MapGroup("/api/jobs").WithTags("Hiring teams");
        jobs.MapGet("/{jobId:guid}/hiring-teams", ListTeams);
        jobs.MapPost("/{jobId:guid}/hiring-teams", CreateTeam);

        var teams = app.MapGroup("/api/hiring-teams").WithTags("Hiring teams");
        teams.MapGet("/directory", Directory);
        teams.MapPut("/{teamId:guid}", RenameTeam);
        teams.MapDelete("/{teamId:guid}", DeleteTeam);
        teams.MapPost("/{teamId:guid}/members", AddMember);
        teams.MapPut("/{teamId:guid}/members/{userId:guid}", ChangeMemberRole);
        teams.MapDelete("/{teamId:guid}/members/{userId:guid}", RemoveMember);
    }

    private static async Task<IResult> Directory(HttpContext ctx, CompanyDirectoryClient directory)
    {
        var (denied, _, companyId) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null) return denied;

        var members = await directory.GetMembersAsync(companyId, ctx.RequestAborted);
        return members is null
            ? RecruiterAccess.DirectoryUnavailable()
            : Results.Ok(new { items = members });
    }

    private static async Task<IResult> ListTeams(
        Guid jobId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, _) = await ResolveJobReadAsync(ctx, jobId, db, jobClient);
        if (denied is not null) return denied;

        var teams = await db.HiringTeams
            .Where(team => team.JobId == jobId)
            .Include(team => team.Members)
            .OrderBy(team => team.CreatedAt)
            .ToListAsync(ctx.RequestAborted);

        return Results.Ok(teams.Select(ToDto));
    }

    private static async Task<IResult> CreateTeam(
        Guid jobId,
        HiringTeamCreateRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, scope) = await RecruiterAccess.ResolveJobAsync(ctx, db, jobClient, jobId);
        if (denied is not null) return denied;
        if (!scope!.Access.CanCreateTeam)
        {
            return RecruiterAccess.Forbidden(
                "Only the company owner, the posting recruiter (first team) or a team owner can create a hiring team.");
        }

        HiringTeam team;
        try
        {
            team = new HiringTeam(jobId, scope.Job.CompanyId, request.Name ?? "", scope.UserId);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        team.Members.Add(new HiringTeamMember(team.Id, scope.UserId, HiringTeamRole.Owner, scope.UserId));
        db.HiringTeams.Add(team);
        // A job's first team closes it to everyone outside, so thread access is re-evaluated.
        await ThreadAccess.SyncAsync(db, scope with
        {
            HasTeam = true,
            Members = [.. scope.Members, new TeamMembership(team.Id, scope.UserId, HiringTeamRole.Owner)],
        }, ctx.RequestAborted);
        Record(db, ctx, scope, "team.created", team.Id, label: team.Name);
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Created($"/api/hiring-teams/{team.Id}", ToDto(team));
    }

    private static async Task<IResult> RenameTeam(
        Guid teamId,
        HiringTeamRenameRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, team, scope) = await ResolveManagedTeamAsync(ctx, teamId, db, jobClient);
        if (denied is not null) return denied;

        var previous = team!.Name;
        try
        {
            team.Rename(request.Name ?? "");
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        Record(db, ctx, scope!, "team.renamed", team.Id, label: team.Name, from: previous, to: team.Name);
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Ok(ToDto(team));
    }

    private static async Task<IResult> DeleteTeam(
        Guid teamId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, team, scope) = await ResolveManagedTeamAsync(ctx, teamId, db, jobClient);
        if (denied is not null) return denied;

        db.HiringTeams.Remove(team!);
        var remaining = scope!.Members.Where(member => member.TeamId != team!.Id).ToArray();
        await ThreadAccess.SyncAsync(
            db, scope with { HasTeam = remaining.Length > 0, Members = remaining }, ctx.RequestAborted);
        Record(db, ctx, scope!, "team.deleted", team!.Id, label: team.Name);
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.NoContent();
    }

    private static async Task<IResult> AddMember(
        Guid teamId,
        HiringTeamMemberRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient,
        CompanyDirectoryClient directory)
    {
        var (denied, team, scope) = await ResolveManagedTeamAsync(ctx, teamId, db, jobClient);
        if (denied is not null) return denied;

        if (request.UserId == Guid.Empty)
            return BadRequest("UserId is required.");

        var role = HiringTeamRole.Reviewer;
        if (request.Role is not null && !EnumNames.TryParse(request.Role, out role))
            return BadRequest("Role must be 'Owner', 'Reviewer' or 'Observer'.");

        var invalid = await RecruiterAccess.EnsureCompanyRecruitersAsync(
            ctx, directory, scope!.Job.CompanyId, scope.UserId, request.UserId);
        if (invalid is not null) return invalid;

        if (team!.Members.Any(member => member.UserId == request.UserId))
            return Conflict("This user is already a member of the hiring team.");

        var member = new HiringTeamMember(team.Id, request.UserId, role, scope.UserId);
        db.HiringTeamMembers.Add(member);
        await ThreadAccess.SyncAsync(db, scope with
        {
            HasTeam = true,
            Members = [.. scope.Members, new TeamMembership(team.Id, member.UserId, role)],
        }, ctx.RequestAborted);
        Record(db, ctx, scope, "team.member_added", team.Id,
            subjectUserId: member.UserId, label: team.Name, to: role.ToString());
        try
        {
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (DbUpdateException)
        {
            return Conflict("This user is already a member of the hiring team.");
        }

        return Results.Created(
            $"/api/hiring-teams/{team.Id}/members/{member.UserId}",
            ToDto(member));
    }

    private static async Task<IResult> ChangeMemberRole(
        Guid teamId,
        Guid userId,
        HiringTeamRoleRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, team, scope) = await ResolveManagedTeamAsync(ctx, teamId, db, jobClient);
        if (denied is not null) return denied;

        if (!EnumNames.TryParse(request.Role, out HiringTeamRole role))
            return BadRequest("Role must be 'Owner', 'Reviewer' or 'Observer'.");

        var member = team!.Members.FirstOrDefault(candidate => candidate.UserId == userId);
        if (member is null)
            return NotFound("Team member not found.");
        if (member.Role == role)
            return Results.Ok(ToDto(member));
        if (IsLastOwner(team, member))
            return Conflict("A hiring team must keep at least one owner.");

        var previous = member.Role;
        member.ChangeRole(role);
        Record(db, ctx, scope!, "team.member_role_changed", team.Id,
            subjectUserId: userId, label: team.Name, from: previous.ToString(), to: role.ToString());
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Ok(ToDto(member));
    }

    private static async Task<IResult> RemoveMember(
        Guid teamId,
        Guid userId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, team, scope) = await ResolveManagedTeamAsync(ctx, teamId, db, jobClient);
        if (denied is not null) return denied;

        var member = team!.Members.FirstOrDefault(candidate => candidate.UserId == userId);
        if (member is null)
            return NotFound("Team member not found.");
        if (IsLastOwner(team, member))
            return Conflict("A hiring team must keep at least one owner.");

        db.HiringTeamMembers.Remove(member);
        await ThreadAccess.SyncAsync(db, scope! with
        {
            Members = scope.Members.Where(m => m.TeamId != team.Id || m.UserId != userId).ToArray(),
        }, ctx.RequestAborted);
        Record(db, ctx, scope!, "team.member_removed", team.Id,
            subjectUserId: userId, label: team.Name, from: member.Role.ToString());
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.NoContent();
    }

    private static bool IsLastOwner(HiringTeam team, HiringTeamMember member) =>
        member.Role == HiringTeamRole.Owner
        && team.Members.Count(candidate => candidate.Role == HiringTeamRole.Owner) <= 1;

    private static async Task<(IResult? Denied, HiringTeam? Team, JobScope? Scope)> ResolveManagedTeamAsync(
        HttpContext ctx,
        Guid teamId,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, userId, _) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return (denied, null, null);

        var team = await db.HiringTeams
            .Include(candidate => candidate.Members)
            .FirstOrDefaultAsync(candidate => candidate.Id == teamId, ctx.RequestAborted);
        if (team is null)
            return (NotFound("Hiring team not found."), null, null);

        var (refused, scope) = await RecruiterAccess.ResolveJobAsync(
            ctx, db, jobClient, team.JobId, "Hiring team not found.");
        if (refused is not null)
            return (refused, null, null);

        var role = team.Members.FirstOrDefault(member => member.UserId == userId)?.Role;
        return scope!.Access.CanManage(role)
            ? (null, team, scope)
            : (RecruiterAccess.Forbidden("Only this team's owners and the company owner can manage it."), null, null);
    }

    private static HiringTeamDto ToDto(HiringTeam team) => new(
        team.Id,
        team.JobId,
        team.CompanyId,
        team.Name,
        team.CreatedBy,
        team.Members.Select(ToDto).ToArray());

    private static HiringTeamMemberDto ToDto(HiringTeamMember member) =>
        new(member.UserId, member.Role.ToString(), member.AddedBy);
}
