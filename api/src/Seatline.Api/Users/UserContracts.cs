using System.ComponentModel.DataAnnotations;
using Seatline.Api.Auth;

namespace Seatline.Api.Users;

/// <summary>An account as the box office sees it; <c>Locked</c> says why it has no actions (null, self or demo).</summary>
public sealed record AdminUserDto(
    Guid Id,
    string DisplayName,
    string Email,
    string Role,
    bool Active,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSeenAt,
    string? Locked);

public sealed record AdminUserPageDto(IReadOnlyList<AdminUserDto> Users, int Total, int Page, int PageSize);

public sealed record CreateStaffRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, StringLength(128, MinimumLength = 8)] string Password,
    [Required, StringLength(80, MinimumLength = 2)] string DisplayName,
    [Required, AllowedValues(Roles.Admin, Roles.Validator)] string Role);

public sealed record ChangeRoleRequest(
    [Required, AllowedValues(Roles.Customer, Roles.Admin, Roles.Validator)] string Role);
