using DMS.Api.Data;
using DMS.Api.Models;
using DMS.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using static DMS.Api.Services.AuditActions;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class UsersController(DmsContext context, AuditService auditService, EmailService emailService, GoogleDirectoryUserSyncService googleDirectoryUserSyncService, IConfiguration configuration, ILogger<UsersController> logger) : BaseController, IAsyncActionFilter
{
    // Apply the same policy to single-user changes, bulk imports and future writes.
    [NonAction]
    public async Task OnActionExecutionAsync(ActionExecutingContext action, ActionExecutionDelegate next)
    {
        var method = action.HttpContext.Request.Method;
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method))
        {
            var role = GetCurrentUser().Role;
            if (role == null || !await context.PageAccessRoles.AnyAsync(r => r.Role == role && r.BypassFolderPermissions))
            {
                action.Result = StatusCode(403, new { success = false, error = "Full Access is required to manage user accounts." });
                return;
            }
        }
        await next();
    }

    [HttpGet("google-directory-sync/status")]
    public async Task<ActionResult<object>> GetGoogleDirectorySyncStatus()
    {
        if ((await GetPageAccessRoleAsync(context, GetCurrentUserId()))?.BypassFolderPermissions != true)
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only a Full Access role can view Google Directory sync status" });
        return Ok(new { success = true, data = await googleDirectoryUserSyncService.GetStatusAsync() });
    }

    [HttpGet("google-directory-sync/organizational-units")]
    public async Task<ActionResult<object>> GetGoogleDirectoryOrganizationalUnits(CancellationToken cancellationToken)
    {
        if ((await GetPageAccessRoleAsync(context, GetCurrentUserId()))?.BypassFolderPermissions != true)
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only a Full Access role can view Google Workspace organizational units" });
        try
        {
            return Ok(new { success = true, data = await googleDirectoryUserSyncService.GetOrganizationalUnitsAsync(cancellationToken) });
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not load Google Workspace organizational units");
            return StatusCode(StatusCodes.Status502BadGateway, new { success = false, error = exception.Message });
        }
    }

    [HttpPut("google-directory-sync/configuration")]
    public async Task<ActionResult<object>> SaveGoogleDirectorySyncConfiguration([FromBody] GoogleDirectorySyncConfiguration configuration, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if ((await GetPageAccessRoleAsync(context, userId))?.BypassFolderPermissions != true)
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only a Full Access role can change Google Directory sync settings" });
        try
        {
            var saved = await googleDirectoryUserSyncService.SaveConfigurationAsync(configuration, userId, cancellationToken);
            await auditService.LogAsync(userId, "GOOGLE_DIRECTORY_SYNC_CONFIGURATION_UPDATED", new { saved.Enabled, saved.Frequency, saved.Time, saved.TimeZoneId, OrganizationalUnits = saved.OrganizationalUnitPaths });
            return Ok(new { success = true, data = saved });
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { success = false, error = exception.Message });
        }
    }

    [HttpPost("google-directory-sync")]
    public async Task<ActionResult<object>> RunGoogleDirectorySync(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if ((await GetPageAccessRoleAsync(context, userId))?.BypassFolderPermissions != true)
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only a Full Access role can run Google Directory sync" });
        try
        {
            var result = await googleDirectoryUserSyncService.SyncAsync(cancellationToken, "Manual");
            await auditService.LogAsync(userId, "GOOGLE_DIRECTORY_USERS_SYNCED", result);
            return Ok(new { success = true, data = result });
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Manual Google Directory user sync failed");
            return StatusCode(StatusCodes.Status502BadGateway, new { success = false, error = exception.Message });
        }
    }

    // GET /api/users — list of users
    // Pass `page`/`pageSize` to paginate (used by the Users admin table); omit both to get
    // the full list unpaginated (used by lookup/dropdown callers like Audit Trail and Folder Permissions).
    [HttpGet]
    public async Task<ActionResult<object>> GetUsers(
        [FromQuery] bool? activeOnly = true,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null)
    {
        try
        {
            var query = context.Users.AsQueryable();

            if (activeOnly == true)
                query = query.Where(u => u.IsActive);

            query = query.OrderBy(u => u.FullName);

            int? totalCount = null;
            if (page.HasValue || pageSize.HasValue)
            {
                var effectivePage = Math.Max(1, page ?? 1);
                var effectivePageSize = Math.Clamp(pageSize ?? 20, 1, 500);

                totalCount = await query.CountAsync();
                query = query.Skip((effectivePage - 1) * effectivePageSize).Take(effectivePageSize);
                page = effectivePage;
                pageSize = effectivePageSize;
            }

            var pagedUsers = await query
                .Select(u => new
                {
                    u.UserId,
                    u.Email,
                    u.FullName,
                    u.IsActive,
                    u.CreatedAt,
                    u.LastLoginAt,
                    u.LastHeartbeatAt,
                    u.AvatarUrl,
                    u.Role,
                    u.Department,
                    AuthType = u.SsoSubject != null ? "Google" : "Local"
                })
                .ToListAsync();

            var onlineThreshold = DateTime.UtcNow.AddMinutes(-3);
            var users = pagedUsers.Select(u => new
            {
                u.UserId,
                u.Email,
                u.FullName,
                u.IsActive,
                u.CreatedAt,
                u.LastLoginAt,
                u.AuthType,
                u.AvatarUrl,
                IsOnline = u.LastHeartbeatAt.HasValue && u.LastHeartbeatAt.Value >= onlineThreshold,
                // The user's directly-assigned global role (see PUT /{id}/role),
                // shown as-is on the Users admin page; null means "No Access".
                Role = u.Role,
                Department = u.Department,
                AccessLevel = u.Role ?? "No Access",
            }).ToList();

            logger.LogInformation("Retrieved {Count} users", users.Count);

            if (totalCount.HasValue)
            {
                return Ok(new
                {
                    success = true,
                    data = users,
                    count = users.Count,
                    page,
                    pageSize,
                    totalCount = totalCount.Value,
                    totalPages = (int)Math.Ceiling(totalCount.Value / (double)pageSize!.Value)
                });
            }

            return Ok(new { success = true, data = users, count = users.Count });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving users");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/users/{id} — user details
    [HttpGet("{id}")]
    public async Task<ActionResult<object>> GetUser(Guid id)
    {
        try
        {
            var user = await context.Users
                .FirstOrDefaultAsync(u => u.UserId == id);

            if (user == null)
                return NotFound(new { success = false, error = "User not found" });

            var actor = GetCurrentUserId();
            if (actor != id && (await GetPageAccessRoleAsync(context, actor))?.BypassFolderPermissions != true)
                return Ok(new { success = true, data = new { user.UserId, user.Email, user.FullName, user.AvatarUrl, user.Department } });

            var permissions = await context.FolderPermissions
                .Where(p => p.UserId == id)
                .Select(p => new { p.PermissionId, p.FolderId, p.Role, p.GrantedAt })
                .ToListAsync();

            var taskCount = await context.Tasks
                .Where(t => t.AssignedToId == id && t.Status != "completed")
                .CountAsync();

            logger.LogInformation("Retrieved user {UserId}", id);

            return Ok(new
            {
                success = true,
                data = new
                {
                    user.UserId,
                    user.Email,
                    user.FullName,
                    user.IsActive,
                    user.SsoSubject,
                    user.AvatarUrl,
                    Permissions = permissions,
                    PendingTasks = taskCount,
                    user.Role,
                    user.Department,
                    user.CreatedAt,
                    user.LastLoginAt,
                    user.UpdatedAt
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving user {UserId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/users — create a new user
    [HttpPost]
    public async Task<ActionResult<object>> CreateUser([FromBody] CreateUserRequest req)
    {
        try
        {
            // Validate input
            if (string.IsNullOrWhiteSpace(req.Email))
                return BadRequest(new { success = false, error = "Email is required" });

            if (string.IsNullOrWhiteSpace(req.FullName))
                return BadRequest(new { success = false, error = "Full name is required" });

            // Check for duplicate email
            if (await context.Users.AnyAsync(u => u.Email == req.Email.ToLower()))
                return BadRequest(new { success = false, error = "A user with this email already exists" });

            if (!string.IsNullOrEmpty(req.Password))
            {
                var passwordError = PasswordPolicy.Validate(req.Password, await PlatformSettingsService.LoadSecurityAsync(context));
                if (passwordError != null)
                    return BadRequest(new { success = false, error = passwordError });
            }

            var user = new DmsUser
            {
                UserId = Guid.NewGuid(),
                Email = req.Email.ToLower().Trim(),
                FullName = req.FullName.Trim(),
                Department = CleanDepartment(req.Department),
                SsoSubject = req.SsoSubject?.Trim(),
                PasswordHash = string.IsNullOrEmpty(req.Password) ? null : PasswordHasher.Hash(req.Password),
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            context.Users.Add(user);
            await context.SaveChangesAsync();

            var currentUserId = GetCurrentUserId();
            await auditService.LogAsync(currentUserId, USER_CREATED, new
            {
                user.UserId,
                user.Email,
                user.FullName,
                user.CreatedAt
            });

            logger.LogInformation("Created user {UserId} with email {Email}", user.UserId, user.Email);

            // Local account notifications contain only sign-in instructions.
            if (!string.IsNullOrEmpty(req.Password))
            {
                try
                {
                    var portalUrl = (configuration["Google:FrontendRedirectUrl"] ?? "http://localhost:5174/").TrimEnd('/');
                    var bodyHtml = $"""
                        <p style="margin:0 0 16px;font-size:14px;color:#26334d;">Hello <strong>{System.Net.WebUtility.HtmlEncode(user.FullName)}</strong>,</p>
                        <p style="margin:0 0 20px;font-size:14px;color:#26334d;">Your account on <strong>DMS - Si-Ware Systems</strong> has been created. Contact your administrator through your usual secure channel to obtain your initial password.</p>
                        <table role="presentation" cellpadding="0" cellspacing="0" style="margin:0 0 20px;font-size:14px;color:#26334d;">
                          <tr><td style="padding:4px 12px 4px 0;color:#718198;">Portal URL</td><td><a href="{portalUrl}" style="color:#3f8bca;">{portalUrl}</a></td></tr>
                          <tr><td style="padding:4px 12px 4px 0;color:#718198;">Email</td><td>{System.Net.WebUtility.HtmlEncode(user.Email)}</td></tr>
                        </table>
                        <a href="{portalUrl}" style="display:inline-block;background:#002E5C;color:#ffffff;text-decoration:none;font-size:14px;font-weight:600;padding:10px 20px;border-radius:4px;margin-bottom:16px;">
                          Sign In to Portal
                        </a>
                        <p style="margin:16px 0 0;font-size:13px;color:#b96a08;">⚠ Please change your password after your first login. Keep your credentials confidential and do not share them with anyone.</p>
                        """;
                    var html = EmailService.BuildBrandedHtml("Welcome to Si-Ware DMS", "#002E5C", bodyHtml);
                    await emailService.SendAsync(user.Email, "Welcome to Si-Ware DMS", html,
                        new EmailDeliveryAudit(currentUserId, "account_welcome", user.UserId, user.UserId));
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to send welcome email to new user {UserId}", user.UserId);
                }
            }

            return CreatedAtAction(nameof(GetUser), new { id = user.UserId }, new
            {
                success = true,
                data = new
                {
                    user.UserId,
                    user.Email,
                    user.FullName,
                    user.CreatedAt
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error creating user");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/users/import — bulk-create or safely update users from a CSV export
    // (columns: "User Name", "Email", "Access", "Department" — Access matches an existing
    // Page Access Role by name). Every imported user is created with no
    // local password and no SsoSubject — identical to any other SSO-only
    // account: the only way in is Google, matched by email the first time
    // they actually sign in (see AuthController.VerifyGoogleIdTokenAndUpsertUserAsync).
    // A row with an email that already exists updates only its supplied name,
    // department and recognized role; credentials and SSO identity never change.
    // An unrecognized Access
    // value doesn't reject the row — the user is still created, just with no
    // role assigned, and the admin can fix it manually afterward.
    [HttpPost("import")]
    public async Task<ActionResult<object>> ImportUsers(IFormFile file)
    {
        try
        {
            if (file == null || file.Length == 0)
                return BadRequest(new { success = false, error = "File is required" });

            string text;
            using (var reader = new StreamReader(file.OpenReadStream()))
                text = await reader.ReadToEndAsync();

            var rows = CsvParser.ParseWithHeader(text);
            if (rows.Count == 0)
                return BadRequest(new { success = false, error = "The file has no data rows" });

            var existingUsers = (await context.Users.ToListAsync()).ToDictionary(u => u.Email, StringComparer.OrdinalIgnoreCase);
            var validRoles = await context.PageAccessRoles.Select(r => r.Role).ToListAsync();

            var now = DateTime.UtcNow;
            var created = new List<object>();
            var updated = new List<object>();
            var skipped = new List<object>();

            foreach (var row in rows)
            {
                var fullName = row.GetValue("User Name").Trim();
                if (string.IsNullOrEmpty(fullName)) fullName = row.GetValue("Full Name").Trim();
                var email = row.GetValue("Email").Trim().ToLowerInvariant();
                var access = row.GetValue("Access").Trim();
                if (string.IsNullOrEmpty(access)) access = row.GetValue("Role").Trim();
                var department = CleanDepartment(row.GetValue("Department"));

                if (string.IsNullOrEmpty(email))
                {
                    skipped.Add(new { Row = string.IsNullOrEmpty(fullName) ? "(blank row)" : fullName, Reason = "Missing email" });
                    continue;
                }
                string? role = null;
                string? warning = null;
                if (!string.IsNullOrEmpty(access))
                {
                    var matchedRole = validRoles.FirstOrDefault(r => string.Equals(r, access, StringComparison.OrdinalIgnoreCase));
                    if (matchedRole != null) role = matchedRole;
                    else warning = $"Unknown role '{access}' — created with no role assigned";
                }

                if (existingUsers.TryGetValue(email, out var existing))
                {
                    if (existing.UserId == GetCurrentUserId() && role != null && role != existing.Role)
                        return BadRequest(new { success = false, error = "You cannot change your own role" });
                    if (!string.IsNullOrEmpty(fullName)) existing.FullName = fullName;
                    if (department != null) existing.Department = department;
                    if (!string.IsNullOrEmpty(access) && role != null) existing.Role = role;
                    existing.UpdatedAt = now;
                    updated.Add(new { Email = email, FullName = existing.FullName, Role = existing.Role, Department = existing.Department, Warning = warning });
                    continue;
                }
                var imported = new DmsUser
                {
                    UserId = Guid.NewGuid(),
                    Email = email,
                    FullName = string.IsNullOrEmpty(fullName) ? email : fullName,
                    Role = role,
                    Department = department,
                    PasswordHash = null,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                context.Users.Add(imported);
                existingUsers[email] = imported;
                created.Add(new { Email = email, FullName = fullName, Role = role, Department = department, Warning = warning });
            }

            await context.SaveChangesAsync();

            await auditService.LogAsync(GetCurrentUserId(), USERS_IMPORTED, new { CreatedCount = created.Count, UpdatedCount = updated.Count, SkippedCount = skipped.Count });

            return Ok(new { success = true, data = new { created, updated, skipped } });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error importing users from CSV");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    private static string? CleanDepartment(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, 160)];

    // PUT /api/users/{id} — update user
    [HttpPut("{id}")]
    public async Task<ActionResult<object>> UpdateUser(Guid id, [FromBody] UpdateUserRequest req)
    {
        try
        {
            if (req.IsActive == false && id == GetCurrentUserId())
                return BadRequest(new { success = false, error = "You cannot deactivate your own account" });

            var user = await context.Users
                .FirstOrDefaultAsync(u => u.UserId == id);

            if (user == null)
                return NotFound(new { success = false, error = "User not found" });

            var previousFullName = user.FullName;
            var previousEmail = user.Email;
            var previousIsActive = user.IsActive;
            var previousDepartment = user.Department;

            if (!string.IsNullOrWhiteSpace(req.FullName))
                user.FullName = req.FullName.Trim();

            if (!string.IsNullOrWhiteSpace(req.Email))
            {
                // Email doubles as the login username for local accounts, but
                // for an SSO account it's the identity Google itself asserts —
                // changing it here would desync the account from what Google
                // actually sends back on the next sign-in, so only local
                // (no SsoSubject) accounts can have it edited.
                if (user.SsoSubject != null)
                    return BadRequest(new { success = false, error = "This is a Google sign-in account — its email is managed by Google, not editable here" });

                var newEmail = req.Email.Trim().ToLowerInvariant();
                if (!System.Text.RegularExpressions.Regex.IsMatch(newEmail, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                    return BadRequest(new { success = false, error = "Enter a valid email address" });

                if (newEmail != user.Email.ToLowerInvariant()
                    && await context.Users.AnyAsync(u => u.UserId != id && u.Email.ToLower() == newEmail))
                    return BadRequest(new { success = false, error = "Another user already has this email" });

                user.Email = newEmail;
            }

            if (req.IsActive.HasValue)
                user.IsActive = req.IsActive.Value;
            if (req.Department != null)
                user.Department = CleanDepartment(req.Department);

            user.UpdatedAt = DateTime.UtcNow;

            context.Users.Update(user);
            await context.SaveChangesAsync();

            var currentUserId = GetCurrentUserId();
            await auditService.LogAsync(currentUserId, USER_UPDATED, new
            {
                user.UserId,
                user.FullName,
                Changes = AuditService.BuildChanges(
                    ("Full Name", previousFullName, user.FullName),
                    ("Email", previousEmail, user.Email),
                    ("Active", previousIsActive, user.IsActive),
                    ("Department", previousDepartment, user.Department)),
            });

            logger.LogInformation("Updated user {UserId}", id);

            return Ok(new
            {
                success = true,
                data = new
                {
                    user.UserId,
                    user.Email,
                    user.FullName,
                    user.IsActive,
                    user.Department,
                    user.UpdatedAt
                }
            });
        }
        catch (DbUpdateException)
        {
            return BadRequest(new { success = false, error = "Another user already has this email" });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error updating user {UserId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // PUT /api/users/{id}/role — assign (or clear) a user's global role
    [HttpPut("{id}/role")]
    public async Task<ActionResult<object>> UpdateUserRole(Guid id, [FromBody] UpdateUserRoleRequest req)
    {
        try
        {
            var currentUserId = GetCurrentUserId();
            if (id == currentUserId)
                return BadRequest(new { success = false, error = "You cannot change your own role" });

            var user = await context.Users.FirstOrDefaultAsync(u => u.UserId == id);
            if (user == null)
                return NotFound(new { success = false, error = "User not found" });

            var role = string.IsNullOrWhiteSpace(req.Role) ? null : req.Role.Trim();
            if (role != null && !await context.PageAccessRoles.AnyAsync(r => r.Role == role))
                return BadRequest(new { success = false, error = $"Unknown role '{role}'" });

            user.Role = role;
            user.UpdatedAt = DateTime.UtcNow;

            context.Users.Update(user);
            await context.SaveChangesAsync();

            await auditService.LogAsync(currentUserId, USER_ROLE_UPDATED, new
            {
                user.UserId,
                user.Email,
                NewRole = role,
            });

            logger.LogInformation("Updated role for user {UserId} to {Role}", id, role ?? "(none)");

            return Ok(new { success = true, data = new { user.UserId, Role = role } });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error updating role for user {UserId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // DELETE /api/users/{id} — deactivate user (soft delete, not a real delete)
    [HttpDelete("{id}")]
    public async Task<ActionResult<object>> DeactivateUser(Guid id)
    {
        try
        {
            var currentUserId = GetCurrentUserId();
            if (id == currentUserId)
                return BadRequest(new { success = false, error = "You cannot deactivate your own account" });

            var user = await context.Users
                .FirstOrDefaultAsync(u => u.UserId == id);

            if (user == null)
                return NotFound(new { success = false, error = "User not found" });

            user.IsActive = false;
            user.UpdatedAt = DateTime.UtcNow;

            context.Users.Update(user);
            await context.SaveChangesAsync();

            await auditService.LogAsync(currentUserId, USER_DEACTIVATED, new
            {
                user.UserId,
                user.Email,
                user.FullName,
                DeactivatedAt = DateTime.UtcNow
            });

            logger.LogInformation("Deactivated user {UserId}", id);

            return Ok(new { success = true, message = "User deactivated successfully" });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error deactivating user {UserId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // PUT /api/users/{id}/reset-password — reset password (for local users)
    [HttpPut("{id}/reset-password")]
    public async Task<ActionResult<object>> ResetPassword(Guid id, [FromBody] ResetPasswordRequest req)
    {
        try
        {
            if (string.IsNullOrEmpty(req.NewPassword))
                return BadRequest(new { success = false, error = "Password is required" });

            var passwordError = PasswordPolicy.Validate(req.NewPassword, await PlatformSettingsService.LoadSecurityAsync(context));
            if (passwordError != null)
                return BadRequest(new { success = false, error = passwordError });

            var user = await context.Users.FirstOrDefaultAsync(u => u.UserId == id);
            if (user == null)
                return NotFound(new { success = false, error = "User not found" });

            if (!AuthController.AllowsLocalPassword(user))
                return BadRequest(new { success = false, error = "This account uses Google sign-in." });

            user.PasswordHash = PasswordHasher.Hash(req.NewPassword);
            user.UpdatedAt = DateTime.UtcNow;

            context.Users.Update(user);
            await context.SaveChangesAsync();

            var currentUserId = GetCurrentUserId();
            await auditService.LogAsync(currentUserId, USER_PASSWORD_RESET, new
            {
                user.UserId,
                user.Email,
                ResetAt = DateTime.UtcNow
            });

            logger.LogInformation("Password reset for user {UserId}", id);

            return Ok(new { success = true, message = "Password reset successfully" });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error resetting password for user {UserId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/users/{id}/transfer-ownership — hands every folder/document
    // owned, task assigned/managed, in-flight checkout, and other live-work
    // reference held by this user over to a different active user, so the
    // account can then actually be permanently deleted instead of just
    // deactivated. Deliberately does NOT touch dms_esignatures.user_id or
    // dms_reminders.recipient_id — both are WORM-protected (UPDATE is
    // rejected at the DB trigger level) since they're historical compliance
    // records, not live ownership; an account that has ever signed or been
    // reminded about something will still block permanent deletion even
    // after a transfer, by design — that's what Deactivate is for.
    [HttpPost("{id}/transfer-ownership")]
    public async Task<ActionResult<object>> TransferOwnership(Guid id, [FromBody] TransferOwnershipRequest req)
    {
        try
        {
            if (req.ToUserId == Guid.Empty)
                return BadRequest(new { success = false, error = "toUserId is required" });
            if (req.ToUserId == id)
                return BadRequest(new { success = false, error = "Source and destination user must be different" });

            var fromUser = await context.Users.FirstOrDefaultAsync(u => u.UserId == id);
            if (fromUser == null)
                return NotFound(new { success = false, error = "Source user not found" });

            var toUser = await context.Users.FirstOrDefaultAsync(u => u.UserId == req.ToUserId);
            if (toUser == null)
                return NotFound(new { success = false, error = "Destination user not found" });
            if (!toUser.IsActive)
                return BadRequest(new { success = false, error = "Cannot transfer ownership to an inactive user" });

            await using var transaction = await context.Database.BeginTransactionAsync();

            var updatedCounts = new Dictionary<string, int>();
            async Task RunAsync(string label, FormattableString sql)
            {
                var rows = await context.Database.ExecuteSqlInterpolatedAsync(sql);
                if (rows > 0) updatedCounts[label] = rows;
            }

            await RunAsync("foldersOwned", $"UPDATE dms_folders SET owner_id = {req.ToUserId} WHERE owner_id = {id}");
            await RunAsync("folderPermissionsGrantedBy", $"UPDATE dms_folder_permissions SET granted_by_id = {req.ToUserId} WHERE granted_by_id = {id}");
            await RunAsync("documentsOwned", $"UPDATE dms_documents SET owner_id = {req.ToUserId} WHERE owner_id = {id}");
            await RunAsync("versionCheckouts", $"UPDATE dms_document_versions SET checked_out_by = {req.ToUserId} WHERE checked_out_by = {id}");
            await RunAsync("versionSubmissions", $"UPDATE dms_document_versions SET submitted_by_id = {req.ToUserId} WHERE submitted_by_id = {id}");
            await RunAsync("versionApprovals", $"UPDATE dms_document_versions SET approved_by_id = {req.ToUserId} WHERE approved_by_id = {id}");
            await RunAsync("workflowStepsAssigned", $"UPDATE dms_workflow_steps SET assigned_to_id = {req.ToUserId} WHERE assigned_to_id = {id}");
            await RunAsync("workflowStepsCompleted", $"UPDATE dms_workflow_steps SET completed_by_id = {req.ToUserId} WHERE completed_by_id = {id}");
            await RunAsync("tasksAssigned", $"UPDATE dms_tasks SET assigned_to_id = {req.ToUserId} WHERE assigned_to_id = {id}");
            await RunAsync("tasksManaged", $"UPDATE dms_tasks SET manager_id = {req.ToUserId} WHERE manager_id = {id}");
            await RunAsync("tasksCompleted", $"UPDATE dms_tasks SET completed_by_id = {req.ToUserId} WHERE completed_by_id = {id}");
            await RunAsync("tasksQaReviewed", $"UPDATE dms_tasks SET qa_reviewed_by_id = {req.ToUserId} WHERE qa_reviewed_by_id = {id}");
            await RunAsync("approvalsCreated", $"UPDATE dms_approvals SET created_by = {req.ToUserId} WHERE created_by = {id}");
            await RunAsync("accessOverridesCreated", $"UPDATE dms_access_overrides SET created_by = {req.ToUserId} WHERE created_by = {id}");
            await RunAsync("auditCalendarEventsPosted", $"UPDATE dms_audit_calendar_events SET posted_by = {req.ToUserId} WHERE posted_by = {id}");
            await RunAsync("taskAttachmentsUploaded", $"UPDATE dms_task_attachments SET uploaded_by = {req.ToUserId} WHERE uploaded_by = {id}");

            await transaction.CommitAsync();

            var currentUserId = GetCurrentUserId();
            await auditService.LogAsync(currentUserId, USER_OWNERSHIP_TRANSFERRED, new
            {
                FromUserId = id,
                FromEmail = fromUser.Email,
                ToUserId = req.ToUserId,
                ToEmail = toUser.Email,
                Updated = updatedCounts,
            });

            logger.LogInformation("Transferred ownership from user {FromUserId} to {ToUserId}", id, req.ToUserId);

            var remainingEsignatures = await context.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM dms_esignatures WHERE user_id = {id}").FirstOrDefaultAsync();
            var remainingReminders = await context.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM dms_reminders WHERE recipient_id = {id}").FirstOrDefaultAsync();
            string? note = null;
            if (remainingEsignatures > 0 || remainingReminders > 0)
                note = "This user still has e-signatures and/or reminders on record — those are permanent compliance history and can't be reassigned, so this account still can't be permanently deleted. Deactivate it instead.";

            return Ok(new { success = true, updated = updatedCounts, note });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error transferring ownership from user {FromUserId} to {ToUserId}", id, req.ToUserId);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // DELETE /api/users/{id}/permanent — permanent delete (cannot be undone)
    [HttpDelete("{id}/permanent")]
    public async Task<ActionResult<object>> DeleteUserPermanently(Guid id)
    {
        try
        {
            var currentUserId = GetCurrentUserId();
            if (id == currentUserId)
                return BadRequest(new { success = false, error = "You cannot delete your own account" });

            var user = await context.Users.FirstOrDefaultAsync(u => u.UserId == id);
            if (user == null)
                return NotFound(new { success = false, error = "User not found" });

            await auditService.LogAsync(currentUserId, USER_DELETED, new
            {
                user.UserId,
                user.Email,
                user.FullName,
                DeletedAt = DateTime.UtcNow
            });

            context.Users.Remove(user);
            await context.SaveChangesAsync();

            logger.LogInformation("Permanently deleted user {UserId}", id);

            return Ok(new { success = true, message = "User permanently deleted" });
        }
        catch (DbUpdateException)
        {
            return Conflict(new
            {
                success = false,
                error = "This user cannot be deleted because they still have documents, tasks, or signatures associated with them. Deactivate them instead."
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error permanently deleting user {UserId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }
}

public record CreateUserRequest(string Email, string FullName, string? SsoSubject = null, string? Password = null, string? Department = null);
public record UpdateUserRequest(string? FullName = null, bool? IsActive = null, string? Email = null, string? Department = null);
public record UpdateUserRoleRequest(string? Role);
public record ResetPasswordRequest(string NewPassword);
public record TransferOwnershipRequest(Guid ToUserId);
