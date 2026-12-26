using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Demo;

namespace Seatline.Api.Controllers;

[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public sealed class AuthController(
    UserManager<AppUser> userManager,
    SignInManager<AppUser> signInManager,
    TokenService tokens,
    DemoPrivacy privacy,
    TimeProvider clock) : ControllerBase
{
    /// <summary>Creates a customer account and signs it in.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(AuthConstants.AuthRateLimitPolicy)]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken ct)
    {
        // A demo address is taken even while its account is missing.
        if (privacy.IsSharedAccount(request.Email))
        {
            return AlreadyRegistered();
        }

        var user = new AppUser
        {
            UserName = request.Email,
            Email = request.Email,
            DisplayName = request.DisplayName.Trim(),
            CreatedAt = clock.GetUtcNow(),
        };

        var result = await userManager.CreateAsync(user, request.Password);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code is "DuplicateUserName" or "DuplicateEmail"))
            {
                return AlreadyRegistered();
            }

            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Code, error.Description);
            }

            return ValidationProblem(ModelState);
        }

        await userManager.AddToRoleAsync(user, Roles.Customer);

        var response = await tokens.IssueAsync(user, ct);
        return Created("/api/auth/me", response);
    }

    /// <summary>
    /// Signs in with email and password. Five failed attempts lock the account for 5 minutes, except a demo account in a
    /// public demo.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(AuthConstants.AuthRateLimitPolicy)]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync(request.Email);
        if (user is null)
        {
            return InvalidCredentials();
        }

        // The demo passwords are public, so locking would let anyone keep the others out.
        var lockable = !privacy.IsSharedAccount(user.Email);
        var check = await signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: lockable);
        if (check.IsLockedOut)
        {
            return Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Account locked",
                detail: "Too many failed attempts. Try again in a few minutes.");
        }

        if (!check.Succeeded)
        {
            return InvalidCredentials();
        }

        // Only after the password matched, so the state of an account is not revealed to anyone else.
        if (user.DeactivatedAt is not null)
        {
            return Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Account deactivated",
                detail: "This account has been deactivated.");
        }

        return Ok(await tokens.IssueAsync(user, ct));
    }

    /// <summary>
    /// Exchanges a refresh token for a new token pair. The old refresh token stops working, except to repeat this
    /// request within 60 seconds while the new one has not been used.
    /// </summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(AuthConstants.AuthRateLimitPolicy)]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(RefreshRequest request, CancellationToken ct)
    {
        var response = await tokens.RefreshAsync(request.RefreshToken, ct);
        return response is null
            ? Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid refresh token")
            : Ok(response);
    }

    /// <summary>Revokes a refresh token (sign out on this device).</summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(RefreshRequest request, CancellationToken ct)
    {
        await tokens.RevokeAsync(request.RefreshToken, ct);
        return NoContent();
    }

    /// <summary>Returns the signed-in user.</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Me()
    {
        var user = User.TryGetUserId(out var userId) ? await userManager.FindByIdAsync(userId.ToString()) : null;
        if (user is null)
        {
            return Unauthorized();
        }

        var roles = await userManager.GetRolesAsync(user);
        return Ok(new UserDto(user.Id, user.Email ?? string.Empty, user.DisplayName, [.. roles.Order()]));
    }

    private ObjectResult AlreadyRegistered() => Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Email already registered",
        detail: "An account with this email already exists.");

    private ObjectResult InvalidCredentials() => Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "Invalid credentials",
        detail: "Email or password is incorrect.");
}
