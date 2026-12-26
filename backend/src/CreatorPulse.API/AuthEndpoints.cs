using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using CreatorPulse.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace CreatorPulse.API;

public static class AuthEndpoints
{
    public static WebApplication MapAuthEndpoints(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth");

        auth.MapGet("/options", (IConfiguration configuration, IWebHostEnvironment environment) =>
            Results.Ok(new AuthOptionsResponse(
                environment.IsDevelopment() && configuration.GetValue("DemoAuth:Enabled", true),
                IsConfigured(configuration["Authentication:Google:ClientId"]) &&
                IsConfigured(configuration["Authentication:Google:ClientSecret"]))))
            .AllowAnonymous();

        auth.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Ok(new CsrfTokenResponse(tokens.RequestToken ?? string.Empty));
        }).AllowAnonymous();

        auth.MapPost("/register", async (
            RegistrationRequest request,
            UserManager<CreatorPulseUser> users,
            SignInManager<CreatorPulseUser> signInManager,
            CancellationToken cancellationToken) =>
        {
            if (!new EmailAddressAttribute().IsValid(request.Email) ||
                string.IsNullOrWhiteSpace(request.DisplayName) ||
                request.DisplayName.Length > 120 ||
                string.IsNullOrWhiteSpace(request.Password))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["registration"] = ["Enter a valid email, display name, and password."]
                });
            }

            var user = new CreatorPulseUser
            {
                Id = Guid.NewGuid(),
                UserName = request.Email.Trim(),
                Email = request.Email.Trim(),
                DisplayName = request.DisplayName.Trim(),
                LockoutEnabled = true
            };
            var createResult = await users.CreateAsync(user, request.Password);
            if (!createResult.Succeeded)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["registration"] = ["Registration could not be completed. Check the password requirements or use another email."]
                });
            }

            await signInManager.SignInAsync(user, isPersistent: false);
            return Results.Ok(ToUserResponse(user));
        }).AllowAnonymous().AddEndpointFilter<CsrfValidationEndpointFilter>();

        auth.MapPost("/login", async (
            LoginRequest request,
            SignInManager<CreatorPulseUser> signInManager) =>
        {
            var result = await signInManager.PasswordSignInAsync(
                request.Email.Trim(), request.Password, isPersistent: false, lockoutOnFailure: true);
            return result.Succeeded
                ? Results.Ok(ToUserResponse(await signInManager.UserManager.FindByEmailAsync(request.Email.Trim())))
                : Results.Problem(
                    "The email or password is incorrect.",
                    statusCode: StatusCodes.Status401Unauthorized);
        }).AllowAnonymous().AddEndpointFilter<CsrfValidationEndpointFilter>();

        auth.MapPost("/demo", async (
            SignInManager<CreatorPulseUser> signInManager,
            IConfiguration configuration,
            IWebHostEnvironment environment) =>
        {
            if (!environment.IsDevelopment() || !configuration.GetValue("DemoAuth:Enabled", true))
            {
                return Results.NotFound();
            }

            var demoUser = await signInManager.UserManager.FindByIdAsync(
                EfSocialDataRepository.DemoUserId.ToString());
            if (demoUser is null)
            {
                return Results.Problem(
                    "The demo workspace has not been seeded.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            await signInManager.SignInAsync(demoUser, isPersistent: false);
            return Results.Ok(ToUserResponse(demoUser));
        }).AllowAnonymous().AddEndpointFilter<CsrfValidationEndpointFilter>();

        auth.MapPost("/logout", async (SignInManager<CreatorPulseUser> signInManager) =>
        {
            await signInManager.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization().AddEndpointFilter<CsrfValidationEndpointFilter>();

        auth.MapGet("/me", async (
            ClaimsPrincipal principal,
            UserManager<CreatorPulseUser> users) =>
        {
            var user = await users.GetUserAsync(principal);
            return user is null
                ? Results.Unauthorized()
                : Results.Ok(ToUserResponse(user));
        }).RequireAuthorization();

        auth.MapGet("/google", async (
            SignInManager<CreatorPulseUser> signInManager,
            IConfiguration configuration,
            HttpContext context) =>
        {
            if (!IsConfigured(configuration["Authentication:Google:ClientId"]) ||
                !IsConfigured(configuration["Authentication:Google:ClientSecret"]))
            {
                return Results.Problem(
                    "Google sign-in is not configured.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var properties = signInManager.ConfigureExternalAuthenticationProperties(
                GoogleDefaults.AuthenticationScheme, "/api/auth/google/callback");
            return Results.Challenge(properties, [GoogleDefaults.AuthenticationScheme]);
        }).AllowAnonymous();

        auth.MapGet("/google/callback", async (
            SignInManager<CreatorPulseUser> signInManager,
            UserManager<CreatorPulseUser> users,
            IConfiguration configuration) =>
        {
            var frontend = configuration["Frontend:Origin"] ?? "http://localhost:4200";
            var info = await signInManager.GetExternalLoginInfoAsync();
            if (info is null ||
                !string.Equals(
                    info.Principal.FindFirstValue("email_verified"),
                    "true",
                    StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(info.Principal.FindFirstValue(ClaimTypes.Email)))
            {
                await signInManager.SignOutAsync();
                return Results.Redirect($"{frontend}/?authError=google-sign-in-failed");
            }

            var externalUser = await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
            if (externalUser is null)
            {
                var email = info.Principal.FindFirstValue(ClaimTypes.Email)!.Trim();
                // Never link by email alone. A Google login can create a new confirmed
                // account, but an existing local account must be linked explicitly.
                var existingUser = await users.FindByEmailAsync(email);
                if (existingUser is not null)
                {
                    await signInManager.SignOutAsync();
                    return Results.Redirect($"{frontend}/?authError=google-account-link-required");
                }

                externalUser = new CreatorPulseUser
                {
                    Id = Guid.NewGuid(),
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true,
                    DisplayName = info.Principal.FindFirstValue(ClaimTypes.Name) ?? email,
                    LockoutEnabled = true
                };
                var create = await users.CreateAsync(externalUser);
                if (!create.Succeeded)
                {
                    await signInManager.SignOutAsync();
                    return Results.Redirect($"{frontend}/?authError=google-sign-in-failed");
                }

                var link = await users.AddLoginAsync(externalUser, info);
                if (!link.Succeeded)
                {
                    await signInManager.SignOutAsync();
                    return Results.Redirect($"{frontend}/?authError=google-sign-in-failed");
                }
            }

            await signInManager.SignInAsync(externalUser, isPersistent: false, info.LoginProvider);
            return Results.Redirect(frontend);
        }).AllowAnonymous();

        return app;
    }

    private static AuthenticatedUserResponse ToUserResponse(CreatorPulseUser? user) =>
        new(user?.Id.ToString() ?? string.Empty, user?.Email ?? string.Empty, user?.DisplayName ?? "Creator");

    private static bool IsConfigured(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !value.Contains("replace-me", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("placeholder", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Indicates which sign-in options are configured for this installation.</summary>
public sealed record AuthOptionsResponse(bool DemoLoginEnabled, bool GoogleLoginEnabled);

/// <summary>Contains the request-verification token used by browser write requests.</summary>
public sealed record CsrfTokenResponse(string RequestToken);

/// <summary>Credentials and profile details required to create a CreatorPulse account.</summary>
public sealed record RegistrationRequest(string Email, string Password, string DisplayName);

/// <summary>Credentials required to sign in to a CreatorPulse account.</summary>
public sealed record LoginRequest(string Email, string Password);

/// <summary>Safe public profile returned for the signed-in CreatorPulse user.</summary>
public sealed record AuthenticatedUserResponse(string Id, string Email, string DisplayName);
