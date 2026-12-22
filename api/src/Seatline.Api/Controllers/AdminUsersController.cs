using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Seatline.Api.Auth;
using Seatline.Api.Users;

namespace Seatline.Api.Controllers;

/// <summary>Box office management of accounts: who is a customer, who works at the box office or the door.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/users")]
[Produces("application/json")]
public sealed class AdminUsersController(StaffAccounts accounts, UserQueries queries) : ControllerBase
{
    /// <summary>
    /// Accounts, 50 a page: admins, then validators, then customers, each by display name. <c>search</c> matches
    /// part of the name or email; <c>role</c> keeps one role; <c>page</c> starts at 1.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<AdminUserPageDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AdminUserPageDto>> List(
        [FromQuery] string? search,
        [FromQuery, AllowedValues(null, Roles.Customer, Roles.Admin, Roles.Validator)] string? role,
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        CancellationToken ct = default) =>
        await queries.PageAsync(User.GetUserId(), search, role, page, ct);

    /// <summary>
    /// Creates a box office or door account with an initial password; no email is sent. 409 <c>email_taken</c>.
    /// </summary>
    [HttpPost]
    [ProducesResponseType<AdminUserDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminUserDto>> Create(CreateStaffRequest request, CancellationToken ct)
    {
        var result = await accounts.CreateAsync(User.GetUserId(), request, ct);
        return result.User is { } user ? Created("/api/admin/users", user) : Refused(result);
    }

    /// <summary>Sets the account's one role and closes its sessions. 409 <c>own_account</c> or <c>demo_account</c>.</summary>
    [HttpPut("{id:guid}/role")]
    [ProducesResponseType<AdminUserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminUserDto>> ChangeRole(Guid id, ChangeRoleRequest request, CancellationToken ct) =>
        Changed(await accounts.ChangeRoleAsync(User.GetUserId(), id, request.Role, ct));

    /// <summary>Turns the account off and closes its sessions. 409 <c>own_account</c> or <c>demo_account</c>.</summary>
    [HttpPost("{id:guid}/deactivate")]
    [ProducesResponseType<AdminUserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminUserDto>> Deactivate(Guid id, CancellationToken ct) =>
        Changed(await accounts.SetActiveAsync(User.GetUserId(), id, false, ct));

    /// <summary>Turns the account back on. 409 <c>own_account</c> or <c>demo_account</c>.</summary>
    [HttpPost("{id:guid}/activate")]
    [ProducesResponseType<AdminUserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminUserDto>> Activate(Guid id, CancellationToken ct) =>
        Changed(await accounts.SetActiveAsync(User.GetUserId(), id, true, ct));

    private ActionResult<AdminUserDto> Changed(StaffResult result) =>
        result.User is { } user ? user : Refused(result);

    private ActionResult Refused(StaffResult result)
    {
        switch (result.Refusal)
        {
            case StaffRefusal.NotAdmin:
                return Forbid();
            case StaffRefusal.NotFound:
                return Problem(statusCode: StatusCodes.Status404NotFound, title: "Account not found.");
            case StaffRefusal.OwnAccount:
                return Conflict("own_account", "Your own account.", "You cannot change your own account.");
            case StaffRefusal.DemoAccount:
                return Conflict("demo_account", "Demo account.", "The demo accounts cannot be changed.");
            case StaffRefusal.EmailTaken:
                return Conflict("email_taken", "Email already registered", "An account with this email already exists.");
            default:
                foreach (var error in result.Errors!)
                {
                    ModelState.AddModelError(error.Code, error.Description);
                }

                return ValidationProblem(ModelState);
        }
    }

    private ObjectResult Conflict(string reason, string title, string detail)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(
            HttpContext, StatusCodes.Status409Conflict, title, detail: detail);
        problem.Extensions["reason"] = reason;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }
}
