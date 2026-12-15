using System.Security.Claims;
using CadToCode.Database.Entities;
using CadToCode.Repositories.Interfaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Web.Models;

namespace Web.Controllers;

public class AccountController : Controller
{
    private readonly IUserRepository _users;
    private readonly IPasswordHasher<User> _passwordHasher;

    public AccountController(
        IUserRepository users,
        IPasswordHasher<User> passwordHasher)
    {
        _users = users;
        _passwordHasher = passwordHasher;
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToAction("Index", "Home");
        }

        return View(new LoginViewModel { ReturnUrl = returnUrl });
    }

    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(
        LoginViewModel model,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var email = model.Email.Trim().ToLowerInvariant();
        var user = await _users.GetByEmailAsync(email);

        if (user is null || !user.IsActive)
        {
            ModelState.AddModelError(
                string.Empty,
                "The email address or password is incorrect.");

            return View(model);
        }

        var verification = _passwordHasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            model.Password);

        if (verification == PasswordVerificationResult.Failed)
        {
            ModelState.AddModelError(
                string.Empty,
                "The email address or password is incorrect.");

            return View(model);
        }

        await _users.UpdateLastLoginAsync(user.Id);

        await SignInUserAsync(user, model.RememberMe);

        if (!string.IsNullOrWhiteSpace(model.ReturnUrl)
            && Url.IsLocalUrl(model.ReturnUrl))
        {
            return LocalRedirect(model.ReturnUrl);
        }

        return RedirectToAction("Index", "Home");
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Register()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToAction("Index", "Home");
        }

        return View(new RegisterViewModel());
    }

    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var email = model.Email.Trim().ToLowerInvariant();
        var userName = model.UserName.Trim();

        if (await _users.EmailExistsAsync(email))
        {
            ModelState.AddModelError(
                nameof(model.Email),
                "An account with this email address already exists.");

            return View(model);
        }

        if (await _users.UserNameExistsAsync(userName))
        {
            ModelState.AddModelError(
                nameof(model.UserName),
                "This name is already in use. Please choose another.");

            return View(model);
        }
        var isFirstUser = !await _users.AnyUserExistsAsync();
        var user = new User
        {
            UserName = userName,
            Email = email,
            Role = isFirstUser ? "Operator" : "Viewer",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        user.PasswordHash = _passwordHasher.HashPassword(
            user,
            model.Password);

        await _users.AddAsync(user);
        await SignInUserAsync(user, isPersistent: false);

        return RedirectToAction("Index", "Home");
    }
    [Authorize]
    [HttpGet]
    public async Task<IActionResult> Profile()
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdValue, out var userId))
            return Forbid();

        var user = await _users.GetByIdAsync(userId);

        if (user is null || !user.IsActive)
            return NotFound();

        return View(new ProfileViewModel
        {
            Id = user.Id,
            FullName = user.UserName,
            Email = user.Email,
            Role = user.Role,
            CreatedAtUtc = user.CreatedAt
        });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Profile(ProfileViewModel model)
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdValue, out var userId))
            return Forbid();

        var user = await _users.GetByIdAsync(userId);

        if (user is null || !user.IsActive)
            return NotFound();

        if (model.Id != user.Id)
            return Forbid();

        model.FullName = model.FullName.Trim();
        model.Email = model.Email.Trim().ToLowerInvariant();

        if (!ModelState.IsValid)
        {
            model.Role = user.Role;
            model.CreatedAtUtc = user.CreatedAt;
            return View(model);
        }

        if (!string.Equals(user.Email, model.Email, StringComparison.OrdinalIgnoreCase)
            && await _users.EmailExistsAsync(model.Email))
        {
            ModelState.AddModelError(
                nameof(model.Email),
                "An account with this email address already exists.");
        }

        if (!ModelState.IsValid)
        {
            model.Role = user.Role;
            model.CreatedAtUtc = user.CreatedAt;
            return View(model);
        }

        user.UserName = model.FullName;
        user.Email = model.Email;

        if (!string.IsNullOrWhiteSpace(model.NewPassword))
        {
            user.PasswordHash = _passwordHasher.HashPassword(
                user,
                model.NewPassword);
        }

        await _users.UpdateAsync(user);
        await SignInUserAsync(user, isPersistent: false);

        return RedirectToAction(nameof(Profile));
    }
    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(
            CookieAuthenticationDefaults.AuthenticationScheme);

        return RedirectToAction(nameof(Login));
    }

    private async Task SignInUserAsync(User user, bool isPersistent)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.UserName),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Role, user.Role)
        };

        var identity = new ClaimsIdentity(
            claims,
            CookieAuthenticationDefaults.AuthenticationScheme);

        var principal = new ClaimsPrincipal(identity);

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            new AuthenticationProperties
            {
                IsPersistent = isPersistent,
                AllowRefresh = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddHours(
                    isPersistent ? 24 * 14 : 8)
            });
    }
}