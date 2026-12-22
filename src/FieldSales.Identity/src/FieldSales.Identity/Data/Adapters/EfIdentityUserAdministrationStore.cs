using FieldSales.Identity.Presentation;
using FieldSales.Identity.Services.Persistence;
using System.Data;
using System.Security.Claims;
using FieldSales.Identity.Services;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FieldSales.Identity.Data.Adapters;

/// <summary>
///     EF/ASP.NET Core Identity-backed <see cref="IIdentityUserAdministrationStore" /> adapter. Owns
///     every direct dependency on <see cref="ApplicationUser" />/<see cref="ApplicationDbContext" />,
///     including the transactional protected-admin invariants (self-demotion and last-administrator
///     protection) that must be evaluated atomically alongside the role-membership check they guard.
/// </summary>
public sealed class EfIdentityUserAdministrationStore(
    ApplicationDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager, TimeProvider? timeProvider = null) : IIdentityUserAdministrationStore
{
    private readonly TimeProvider timeProvider = timeProvider ?? TimeProvider.System;
    private readonly ApplicationDbContext dbContext = dbContext;
    private readonly RoleManager<IdentityRole> roleManager = roleManager;
    private readonly UserManager<ApplicationUser> userManager = userManager;

    public async Task<ListResult<UserListItem>> GetUsersAsync(
        ListQuery query,
        CancellationToken cancellationToken = default)
    {
        Pagination pagination = query.Pagination.Normalize();

        IQueryable<ApplicationUser> dbQuery = ApplyFilter(dbContext.Users.AsNoTracking(), query.Filter);

        int totalCount = await dbQuery.CountAsync(cancellationToken);

        DateTimeOffset now = timeProvider.GetUtcNow();

        List<UserListItem> items = await dbQuery
            .OrderBy(u => u.UserName)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(u => new UserListItem
            {
                Id = UserId.Create(u.Id),
                UserName = u.UserName ?? u.Id,
                Email = u.Email,
                FullName = u.FullName,
                IsLockedOut = u.LockoutEnd.HasValue && u.LockoutEnd.Value > now,
                LockoutEnd = u.LockoutEnd
            })
            .ToListAsync(cancellationToken);

        return ListResult<UserListItem>.Page(items, totalCount, pagination);
    }

    public async Task<UserUnlockOutcome> UnlockUserAsync(
        UserId userId, CancellationToken cancellationToken = default)
    {
        string userIdStr = userId.Value ?? string.Empty;
        ApplicationUser? user = await userManager.FindByIdAsync(userIdStr);
        if (user is null) return new UserUnlockOutcome(UserUnlockResult.NotFound, userIdStr);

        string targetName = user.UserName ?? user.Id;

        IdentityResult lockoutResult = await userManager.SetLockoutEndDateAsync(user, null);
        if (!lockoutResult.Succeeded) return new UserUnlockOutcome(UserUnlockResult.Failed(lockoutResult), targetName);

        IdentityResult resetResult = await userManager.ResetAccessFailedCountAsync(user);
        if (!resetResult.Succeeded) return new UserUnlockOutcome(UserUnlockResult.Failed(resetResult), targetName);

        return new UserUnlockOutcome(UserUnlockResult.Succeeded, targetName);
    }

    public async Task<UserCreateOutcome> CreateUserAsync(
        UserCreateInputModel input, CancellationToken cancellationToken = default)
    {
        string userName = input.UserName?.Trim() ?? string.Empty;
        var user = new ApplicationUser
        {
            UserName = userName,
            Email = input.Email.Trim(),
            FullName = string.IsNullOrWhiteSpace(input.FullName) ? null : input.FullName.Trim(),
            EmailConfirmed = true
        };

        IdentityResult result = await userManager.CreateAsync(user, input.Password);
        if (!result.Succeeded)
        {
            AuditReasonCode reasonCode =
                result.Errors.Any(e => e.Code.StartsWith("Duplicate", StringComparison.Ordinal))
                    ? AuditReasonCode.NameCollision
                    : AuditReasonCode.ValidationFailed;
            return new UserCreateOutcome(UserCreateResult.Failed(result.Errors.Select(e => e.Description).ToList()),
                reasonCode);
        }

        return new UserCreateOutcome(UserCreateResult.Succeeded(user.Id), AuditReasonCode.Succeeded);
    }

    public async Task<UserAccountDetails?> FindUserDetailsAsync(UserId userId,
        CancellationToken cancellationToken = default)
    {
        string userIdStr = userId.Value ?? string.Empty;
        ApplicationUser? user = await userManager.FindByIdAsync(userIdStr);
        if (user is null) return null;

        var assignedRoles = (await userManager.GetRolesAsync(user)).OrderBy(r => r).ToList();
        List<string> allRoles =
            await roleManager.Roles.Select(r => r.Name!).OrderBy(r => r).ToListAsync(cancellationToken);
        var claims = (await userManager.GetClaimsAsync(user))
            .Select(c => new UserClaim(c.Type, c.Value))
            .ToList();

        return new UserAccountDetails(
            UserId.Create(user.Id),
            user.UserName ?? user.Id,
            user.Email,
            user.FullName,
            user.LockoutEnd.HasValue && user.LockoutEnd.Value > timeProvider.GetUtcNow(),
            user.LockoutEnd,
            assignedRoles,
            allRoles,
            claims);
    }

    public async Task<RoleAdditionOutcome> AddRoleAsync(UserId userId, string role,
        CancellationToken cancellationToken = default)
    {
        string userIdStr = userId.Value ?? string.Empty;
        return await IdentityTransactions.RetryAsync(dbContext, async () =>
        {
            ApplicationUser? user = await userManager.FindByIdAsync(userIdStr);
            if (user is null) return new RoleAdditionOutcome(RoleAdditionStatus.UserNotFound, userIdStr, null);

            string targetName = user.UserName ?? user.Id;

            if (!await roleManager.RoleExistsAsync(role))
            {
                return new RoleAdditionOutcome(RoleAdditionStatus.RoleNotFound, targetName, null);
            }

            if (await userManager.IsInRoleAsync(user, role))
            {
                return new RoleAdditionOutcome(RoleAdditionStatus.AlreadyMember, targetName, null);
            }

            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            IdentityResult result = await userManager.AddToRoleAsync(user, role);
            return await CompleteIdentityMutationAsync(
                transaction,
                result,
                () => new RoleAdditionOutcome(RoleAdditionStatus.Added, targetName, null),
                errorMessage => new RoleAdditionOutcome(RoleAdditionStatus.ValidationFailed, targetName, errorMessage),
                cancellationToken);
        });
    }

    public Task<RoleRemovalOutcome> RemoveRoleAsync(
        UserId userId,
        string role,
        string protectedRoleName,
        UserId? actingUserId,
        CancellationToken cancellationToken = default)
    {
        string userIdStr = userId.Value ?? string.Empty;
        string? actingUserIdStr = actingUserId?.Value;
        return IdentityTransactions.RetryAsync(dbContext, () =>
            RemoveRoleInTransactionAsync(userIdStr, role, protectedRoleName, actingUserIdStr, cancellationToken));
    }

    private async Task<RoleRemovalOutcome> RemoveRoleInTransactionAsync(
        string userIdStr,
        string role,
        string protectedRoleName,
        string? actingUserIdStr,
        CancellationToken cancellationToken)
    {
        await using IDbContextTransaction transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);

        ApplicationUser? user = await userManager.FindByIdAsync(userIdStr);
        if (user is null)
            return await RollbackRemovalAsync(transaction,
                new RoleRemovalOutcome(RoleRemovalStatus.UserNotFound, userIdStr, false, null), cancellationToken);

        string targetName = user.UserName ?? user.Id;
        IdentityRole? roleEntity = await roleManager.FindByNameAsync(role);
        if (roleEntity is null)
            return await RollbackRemovalAsync(transaction,
                new RoleRemovalOutcome(RoleRemovalStatus.RoleNotFound, targetName, false, null), cancellationToken);

        return await RemoveMembershipAsync(transaction, user, roleEntity, targetName, protectedRoleName,
            actingUserIdStr, cancellationToken);
    }

    private async Task<RoleRemovalOutcome> RemoveMembershipAsync(
        IDbContextTransaction transaction,
        ApplicationUser user,
        IdentityRole roleEntity,
        string targetName,
        string protectedRoleName,
        string? actingUserIdStr,
        CancellationToken cancellationToken)
    {
        bool isMember = await dbContext.UserRoles.AnyAsync(
            ur => ur.UserId == user.Id && ur.RoleId == roleEntity.Id, cancellationToken);
        if (!isMember)
        {
            await transaction.CommitAsync(cancellationToken);
            return new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, targetName, false, null);
        }

        if (await CheckProtectedRoleRemovalAsync(user, roleEntity, protectedRoleName, actingUserIdStr, targetName,
                cancellationToken) is { } blocked)
            return await RollbackRemovalAsync(transaction, blocked, cancellationToken);

        IdentityResult result = await userManager.RemoveFromRoleAsync(user, roleEntity.Name!);
        return await CompleteIdentityMutationAsync(
            transaction,
            result,
            () => new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, targetName, true, null),
            errorMessage => new RoleRemovalOutcome(RoleRemovalStatus.ValidationFailed, targetName, false, errorMessage),
            cancellationToken);
    }

    private async Task<RoleRemovalOutcome?> CheckProtectedRoleRemovalAsync(
        ApplicationUser user,
        IdentityRole roleEntity,
        string protectedRoleName,
        string? actingUserIdStr,
        string targetName,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(roleEntity.Name, protectedRoleName, StringComparison.OrdinalIgnoreCase))
            return null;

        if (UserActionPolicy.IsSelf(actingUserIdStr, user.Id))
            return new RoleRemovalOutcome(RoleRemovalStatus.SelfDemotionBlocked, targetName, false, null);

        int protectedMemberCount = await dbContext.UserRoles
            .CountAsync(ur => ur.RoleId == roleEntity.Id, cancellationToken);
        return protectedMemberCount <= 1
            ? new RoleRemovalOutcome(RoleRemovalStatus.LastProtectedMemberBlocked, targetName, false, null)
            : null;
    }

    private static async Task<RoleRemovalOutcome> RollbackRemovalAsync(
        IDbContextTransaction transaction,
        RoleRemovalOutcome outcome,
        CancellationToken cancellationToken)
    {
        await transaction.RollbackAsync(cancellationToken);
        return outcome;
    }

    public async Task<ClaimMutationOutcome> AddClaimAsync(
        UserId userId, UserClaim claim, CancellationToken cancellationToken = default)
    {
        string claimType = claim.Type ?? string.Empty;
        string claimValue = claim.Value ?? string.Empty;
        string userIdStr = userId.Value ?? string.Empty;
        return await IdentityTransactions.RetryAsync(dbContext, async () =>
        {
            ApplicationUser? user = await userManager.FindByIdAsync(userIdStr);
            if (user is null) return new ClaimMutationOutcome(ClaimMutationStatus.UserNotFound, userIdStr, null);

            string targetName = user.UserName ?? user.Id;

            await using IDbContextTransaction transaction = await dbContext.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken);

            bool alreadyExists = await dbContext.UserClaims.AnyAsync(
                claim => claim.UserId == userIdStr
                         && claim.ClaimType == claimType
                         && claim.ClaimValue == claimValue,
                cancellationToken);
            if (alreadyExists)
            {
                await transaction.RollbackAsync(cancellationToken);

                return new ClaimMutationOutcome(ClaimMutationStatus.AlreadyExists, targetName, null);
            }

            IdentityResult result = await userManager.AddClaimAsync(user, new Claim(claimType, claimValue));
            return await CompleteIdentityMutationAsync(
                transaction,
                result,
                () => new ClaimMutationOutcome(ClaimMutationStatus.Applied, targetName, null),
                errorMessage => new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, targetName, errorMessage),
                cancellationToken);
        });
    }

    public async Task<ClaimMutationOutcome> RemoveClaimAsync(
        UserId userId, UserClaim claim, CancellationToken cancellationToken = default)
    {
        string claimType = claim.Type ?? string.Empty;
        string claimValue = claim.Value ?? string.Empty;
        string userIdStr = userId.Value ?? string.Empty;
        return await IdentityTransactions.RetryAsync(dbContext, async () =>
        {
            ApplicationUser? user = await userManager.FindByIdAsync(userIdStr);
            if (user is null) return new ClaimMutationOutcome(ClaimMutationStatus.UserNotFound, userIdStr, null);

            string targetName = user.UserName ?? user.Id;

            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            IdentityResult result = await userManager.RemoveClaimAsync(user, new Claim(claimType, claimValue));
            return await CompleteIdentityMutationAsync(
                transaction,
                result,
                () => new ClaimMutationOutcome(ClaimMutationStatus.Applied, targetName, null),
                errorMessage => new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, targetName, errorMessage),
                cancellationToken);
        });
    }

    public async Task<SecurityStampRotationOutcome> RotateSecurityStampAsync(
        UserActionContext context, CancellationToken cancellationToken = default)
    {
        UserId userId = context.Target;
        string userIdStr = userId.Value ?? string.Empty;
        string? actingUserIdStr = context.ActingUser?.Value;
        return await IdentityTransactions.RetryAsync(dbContext, async () =>
        {
            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);
            ApplicationUser? user = await userManager.FindByIdAsync(userIdStr);
            if (user is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new SecurityStampRotationOutcome(SecurityStampRotationStatus.UserNotFound, userIdStr);
            }

            string targetName = user.UserName ?? user.Id;
            if (UserActionPolicy.IsSelf(actingUserIdStr, user.Id))
            {
                await transaction.RollbackAsync(cancellationToken);
                return new SecurityStampRotationOutcome(SecurityStampRotationStatus.SelfActionBlocked, targetName);
            }

            IdentityResult stampResult = await userManager.UpdateSecurityStampAsync(user);
            if (!stampResult.Succeeded)
                throw new InvalidOperationException("The user's security stamp could not be updated.");

            await transaction.CommitAsync(cancellationToken);
            return new SecurityStampRotationOutcome(SecurityStampRotationStatus.Succeeded, targetName);
        });
    }

    public async Task<PasswordResetOutcome> ResetPasswordAsync(
        UserId userId, string newPassword, CancellationToken cancellationToken = default)
    {
        string userIdStr = userId.Value ?? string.Empty;
        return await IdentityTransactions.RetryAsync(dbContext, async () =>
        {
            ApplicationUser? user = await userManager.FindByIdAsync(userIdStr);
            if (user is null) return new PasswordResetOutcome(PasswordResetStatus.UserNotFound, userIdStr, null);

            string targetName = user.UserName ?? user.Id;

            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            string token = await userManager.GeneratePasswordResetTokenAsync(user);
            IdentityResult result = await userManager.ResetPasswordAsync(user, token, newPassword);

            return await CompleteIdentityMutationAsync(
                transaction,
                result,
                () => new PasswordResetOutcome(PasswordResetStatus.Succeeded, targetName, null),
                errorMessage => new PasswordResetOutcome(PasswordResetStatus.ValidationFailed, targetName, errorMessage),
                cancellationToken);
        });
    }

    public Task<UserSuspendOutcome> SuspendUserAsync(
        UserActionContext context, CancellationToken cancellationToken = default) =>
        ExecuteSelfGuardedMutationAsync(
            context,
            user => userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue),
            userIdStr => new UserSuspendOutcome(UserSuspendStatus.UserNotFound, userIdStr),
            targetName => new UserSuspendOutcome(UserSuspendStatus.SelfActionBlocked, targetName),
            targetName => new UserSuspendOutcome(UserSuspendStatus.ValidationFailed, targetName),
            targetName => new UserSuspendOutcome(UserSuspendStatus.Succeeded, targetName),
            cancellationToken);

    public Task<UserDeleteOutcome> DeleteUserAsync(
        UserActionContext context, CancellationToken cancellationToken = default) =>
        // Note: Since DeleteAsync doesn't always automatically persist everything depending on how UserManager is configured, 
        // ensure DB is saved.
        ExecuteSelfGuardedMutationAsync(
            context,
            userManager.DeleteAsync,
            userIdStr => new UserDeleteOutcome(UserDeleteStatus.UserNotFound, userIdStr),
            targetName => new UserDeleteOutcome(UserDeleteStatus.SelfActionBlocked, targetName),
            targetName => new UserDeleteOutcome(UserDeleteStatus.ValidationFailed, targetName),
            targetName => new UserDeleteOutcome(UserDeleteStatus.Succeeded, targetName),
            cancellationToken);

    private Task<TOutcome> ExecuteSelfGuardedMutationAsync<TOutcome>(
        UserActionContext context,
        Func<ApplicationUser, Task<IdentityResult>> mutateAsync,
        Func<string, TOutcome> onNotFound,
        Func<string, TOutcome> onSelfBlocked,
        Func<string, TOutcome> onValidationFailed,
        Func<string, TOutcome> onSucceeded,
        CancellationToken cancellationToken)
    {
        string userIdStr = context.Target.Value ?? string.Empty;
        string? actingUserIdStr = context.ActingUser?.Value;
        return IdentityTransactions.RetryAsync(dbContext, async () =>
        {
            ApplicationUser? user = await userManager.FindByIdAsync(userIdStr);
            if (user is null) return onNotFound(userIdStr);

            string targetName = user.UserName ?? user.Id;
            if (UserActionPolicy.IsSelf(actingUserIdStr, user.Id)) return onSelfBlocked(targetName);

            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            IdentityResult result = await mutateAsync(user);
            return await CompleteIdentityMutationAsync(
                transaction,
                result,
                () => onSucceeded(targetName),
                _ => onValidationFailed(targetName),
                cancellationToken);
        });
    }

    private async Task<TOutcome> CompleteIdentityMutationAsync<TOutcome>(
        IDbContextTransaction transaction,
        IdentityResult result,
        Func<TOutcome> onSuccess,
        Func<string, TOutcome> onFailure,
        CancellationToken cancellationToken)
    {
        if (!result.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken);
            return onFailure(result.Describe());
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return onSuccess();
    }

    private static IQueryable<ApplicationUser> ApplyFilter(IQueryable<ApplicationUser> query, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return query;

        string? escaped = LikeExtensions.EscapeLikePattern(filter.Trim().ToUpperInvariant());
        string pattern = $"%{escaped}%";

        return query.Where(u =>
            (u.NormalizedUserName != null && EF.Functions.Like(u.NormalizedUserName, pattern)) ||
            (u.NormalizedEmail != null && EF.Functions.Like(u.NormalizedEmail, pattern)) ||
#pragma warning disable CA1304, CA1311 // EF Core translates string.ToUpper() to SQL UPPER(); ToUpperInvariant() can break SQL translation.
            (u.FullName != null && EF.Functions.Like(u.FullName.ToUpper(), pattern)));
#pragma warning restore CA1304, CA1311
    }
}
