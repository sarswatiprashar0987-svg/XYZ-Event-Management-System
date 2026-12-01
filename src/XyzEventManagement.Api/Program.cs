using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

var jwtKey = builder.Configuration["Jwt__Key"]
    ?? builder.Configuration["Jwt:Key"]
    ?? "XYZ_Events_Capstone_Secret_Key_2026_Change_In_Azure!";

var jwtIssuer = builder.Configuration["Jwt__Issuer"]
    ?? builder.Configuration["Jwt:Issuer"]
    ?? "XyzEventManagement";

var jwtAudience = builder.Configuration["Jwt__Audience"]
    ?? builder.Configuration["Jwt:Audience"]
    ?? "XyzEventManagementUsers";

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
        };
    });

builder.Services.AddAuthorization();
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new
{
    status = "Healthy",
    service = "XYZ Event Management API",
    timestamp = DateTime.UtcNow
}));

var users = new List<DemoUser>
{
    new(1, "Super Admin", "admin@xyzevents.com", HashPassword("Admin@123"), "SuperAdmin", true),
    new(2, "Event Organiser", "organiser@xyzevents.com", HashPassword("Org@123"), "EventOrganiser", true),
    new(3, "Participant User", "participant@xyzevents.com", HashPassword("Part@123"), "Participant", true)
};

var events = new List<DemoEvent>
{
    new(1, "Cloud & .NET Summit", "Conference", "Hands-on sessions on .NET 8, CI/CD, and Azure.", "Bhopal Tech Hub", DateTime.UtcNow.AddDays(10), 2, 0, "Published", 2)
};

var bookings = new List<DemoBooking>();
var nextUserId = 4;
var nextEventId = 2;
var nextBookingId = 1;
var lockObj = new object();

app.MapPost("/api/auth/register", (RegisterRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Password))
    {
        return Results.BadRequest(new { message = "Email and password are required." });
    }

    lock (lockObj)
    {
        if (users.Any(u => u.Email.Equals(req.Email, StringComparison.OrdinalIgnoreCase)))
        {
            return Results.Conflict(new { message = "Email is already registered." });
        }

        var user = new DemoUser(
            nextUserId++,
            string.IsNullOrWhiteSpace(req.FullName) ? "Participant" : req.FullName.Trim(),
            req.Email.Trim(),
            HashPassword(req.Password),
            "Participant",
            true
        );
        users.Add(user);

        var token = GenerateJwt(user, jwtKey, jwtIssuer, jwtAudience);
        return Results.Ok(new { token, role = user.Role, fullName = user.FullName, email = user.Email });
    }
});

app.MapPost("/api/auth/login", (LoginRequest req) =>
{
    var user = users.FirstOrDefault(u =>
        u.Email.Equals(req.Email, StringComparison.OrdinalIgnoreCase) && u.IsActive);

    if (user is null || user.PasswordHash != HashPassword(req.Password))
    {
        return Results.Unauthorized();
    }

    var token = GenerateJwt(user, jwtKey, jwtIssuer, jwtAudience);
    return Results.Ok(new { token, role = user.Role, fullName = user.FullName, email = user.Email });
});

app.MapGet("/api/auth/users", (ClaimsPrincipal user) =>
{
    if (!IsInRole(user, "SuperAdmin")) return Results.Forbid();
    return Results.Ok(users.Select(u => new { u.Id, u.FullName, u.Email, u.Role, u.IsActive }));
}).RequireAuthorization();

app.MapPatch("/api/auth/users/{id:int}/role", (int id, RoleUpdateRequest req, ClaimsPrincipal user) =>
{
    if (!IsInRole(user, "SuperAdmin")) return Results.Forbid();
    lock (lockObj)
    {
        var idx = users.FindIndex(u => u.Id == id);
        if (idx < 0) return Results.NotFound();
        var target = users[idx];
        users[idx] = target with { Role = req.Role, IsActive = req.IsActive ?? target.IsActive };
        return Results.Ok(new { users[idx].Id, users[idx].FullName, users[idx].Email, users[idx].Role, users[idx].IsActive });
    }
}).RequireAuthorization();

app.MapGet("/api/events", (ClaimsPrincipal user) =>
{
    var role = user.FindFirstValue(ClaimTypes.Role) ?? "Participant";
    var result = (role is "SuperAdmin" or "EventOrganiser")
        ? events
        : events.Where(e => e.Status == "Published").ToList();
    return Results.Ok(result);
});

app.MapPost("/api/events", (EventCreateRequest req, ClaimsPrincipal user) =>
{
    if (!IsInRole(user, "EventOrganiser", "SuperAdmin")) return Results.Forbid();
    if (req.MaxCapacity <= 0) return Results.BadRequest(new { message = "MaxCapacity must be greater than 0." });

    lock (lockObj)
    {
        var orgId = int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : 2;
        var ev = new DemoEvent(
            nextEventId++,
            req.Title.Trim(),
            string.IsNullOrWhiteSpace(req.Category) ? "General" : req.Category.Trim(),
            req.Description.Trim(),
            req.Location.Trim(),
            req.EventDate,
            req.MaxCapacity,
            0,
            "Draft",
            orgId
        );
        events.Add(ev);
        return Results.Ok(ev);
    }
}).RequireAuthorization();

app.MapPut("/api/events/{id:int}", (int id, EventUpdateRequest req, ClaimsPrincipal user) =>
{
    if (!IsInRole(user, "EventOrganiser", "SuperAdmin")) return Results.Forbid();
    lock (lockObj)
    {
        var idx = events.FindIndex(e => e.Id == id);
        if (idx < 0) return Results.NotFound();
        var current = events[idx];
        var newCap = req.MaxCapacity > 0 ? req.MaxCapacity : current.MaxCapacity;
        events[idx] = current with
        {
            Title = string.IsNullOrWhiteSpace(req.Title) ? current.Title : req.Title.Trim(),
            Category = string.IsNullOrWhiteSpace(req.Category) ? current.Category : req.Category.Trim(),
            Description = string.IsNullOrWhiteSpace(req.Description) ? current.Description : req.Description.Trim(),
            Location = string.IsNullOrWhiteSpace(req.Location) ? current.Location : req.Location.Trim(),
            EventDate = req.EventDate ?? current.EventDate,
            MaxCapacity = newCap
        };
        return Results.Ok(events[idx]);
    }
}).RequireAuthorization();

app.MapPatch("/api/events/{id:int}/publish", (int id, ClaimsPrincipal user) =>
{
    if (!IsInRole(user, "EventOrganiser", "SuperAdmin")) return Results.Forbid();
    lock (lockObj)
    {
        var idx = events.FindIndex(e => e.Id == id);
        if (idx < 0) return Results.NotFound();
        events[idx] = events[idx] with { Status = "Published" };
        return Results.Ok(events[idx]);
    }
}).RequireAuthorization();

app.MapDelete("/api/events/{id:int}", (int id, ClaimsPrincipal user) =>
{
    if (!IsInRole(user, "EventOrganiser", "SuperAdmin")) return Results.Forbid();
    lock (lockObj)
    {
        var idx = events.FindIndex(e => e.Id == id);
        if (idx < 0) return Results.NotFound();
        events[idx] = events[idx] with { Status = "Cancelled" };
        return Results.Ok(events[idx]);
    }
}).RequireAuthorization();

app.MapPost("/api/bookings/{eventId:int}", (int eventId, ClaimsPrincipal user) =>
{
    var userId = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    lock (lockObj)
    {
        var evIdx = events.FindIndex(e => e.Id == eventId);
        if (evIdx < 0) return Results.NotFound(new { message = "Event not found." });

        var ev = events[evIdx];
        if (ev.Status != "Published")
        {
            return Results.BadRequest(new { message = "Bookings are only open for published events." });
        }

        var duplicate = bookings.Any(b =>
            b.EventId == eventId &&
            b.UserId == userId &&
            b.Status is "Confirmed" or "Waitlisted");

        if (duplicate)
        {
            return Results.Conflict(new { message = "Duplicate registration is not allowed for this event." });
        }

        string status;
        if (ev.BookedCount < ev.MaxCapacity)
        {
            status = "Confirmed";
            events[evIdx] = ev with { BookedCount = ev.BookedCount + 1 };
        }
        else
        {
            status = "Waitlisted";
        }

        var booking = new DemoBooking(nextBookingId++, eventId, userId, status, DateTime.UtcNow);
        bookings.Add(booking);
        return Results.Ok(booking);
    }
}).RequireAuthorization();

app.MapPost("/api/bookings/{bookingId:int}/cancel", (int bookingId, ClaimsPrincipal user) =>
{
    var userId = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    var role = user.FindFirstValue(ClaimTypes.Role) ?? "Participant";

    lock (lockObj)
    {
        var bIdx = bookings.FindIndex(b => b.Id == bookingId);
        if (bIdx < 0) return Results.NotFound(new { message = "Booking not found." });

        var current = bookings[bIdx];
        if (current.UserId != userId && role is not ("SuperAdmin" or "EventOrganiser"))
        {
            return Results.Forbid();
        }

        if (current.Status == "Cancelled")
        {
            return Results.BadRequest(new { message = "Booking is already cancelled." });
        }

        var wasConfirmed = current.Status == "Confirmed";
        bookings[bIdx] = current with { Status = "Cancelled" };

        if (wasConfirmed)
        {
            var nextWaitlistedIdx = bookings.FindIndex(b =>
                b.EventId == current.EventId && b.Status == "Waitlisted");

            if (nextWaitlistedIdx >= 0)
            {
                bookings[nextWaitlistedIdx] = bookings[nextWaitlistedIdx] with { Status = "Confirmed" };
            }
            else
            {
                var evIdx = events.FindIndex(e => e.Id == current.EventId);
                if (evIdx >= 0 && events[evIdx].BookedCount > 0)
                {
                    events[evIdx] = events[evIdx] with { BookedCount = events[evIdx].BookedCount - 1 };
                }
            }
        }

        return Results.Ok(bookings[bIdx]);
    }
}).RequireAuthorization();

app.MapGet("/api/bookings/my", (ClaimsPrincipal user) =>
{
    var userId = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    var myBookings = bookings
        .Where(b => b.UserId == userId)
        .Select(b => new
        {
            b.Id,
            b.EventId,
            EventTitle = events.FirstOrDefault(e => e.Id == b.EventId)?.Title ?? "Event",
            b.Status,
            b.BookedAt
        });
    return Results.Ok(myBookings);
}).RequireAuthorization();

app.MapGet("/api/bookings/event/{eventId:int}", (int eventId, ClaimsPrincipal user) =>
{
    if (!IsInRole(user, "EventOrganiser", "SuperAdmin")) return Results.Forbid();
    var list = bookings
        .Where(b => b.EventId == eventId)
        .Select(b => new
        {
            b.Id,
            b.EventId,
            b.UserId,
            ParticipantName = users.FirstOrDefault(u => u.Id == b.UserId)?.FullName ?? "User",
            ParticipantEmail = users.FirstOrDefault(u => u.Id == b.UserId)?.Email ?? "",
            b.Status,
            b.BookedAt
        });
    return Results.Ok(list);
}).RequireAuthorization();

app.MapGet("/api/reports/summary", (ClaimsPrincipal user) =>
{
    if (!IsInRole(user, "EventOrganiser", "SuperAdmin")) return Results.Forbid();

    var totalEvents = events.Count;
    var publishedEvents = events.Count(e => e.Status == "Published");
    var totalCapacity = events.Sum(e => e.MaxCapacity);
    var confirmedBookings = bookings.Count(b => b.Status == "Confirmed");
    var waitlistedBookings = bookings.Count(b => b.Status == "Waitlisted");
    var cancelledBookings = bookings.Count(b => b.Status == "Cancelled");
    var utilizationPercent = totalCapacity > 0
        ? Math.Round((double)confirmedBookings / totalCapacity * 100, 1)
        : 0;

    return Results.Ok(new
    {
        totalEvents,
        publishedEvents,
        totalCapacity,
        confirmedBookings,
        waitlistedBookings,
        cancelledBookings,
        utilizationPercent
    });
}).RequireAuthorization();

app.MapFallbackToFile("index.html");

app.Run();

static string HashPassword(string password)
{
    var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(password));
    return Convert.ToHexString(bytes);
}

static string GenerateJwt(DemoUser user, string key, string issuer, string audience)
{
    var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));
    var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);

    var claims = new[]
    {
        new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
        new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
        new Claim(JwtRegisteredClaimNames.Email, user.Email),
        new Claim(ClaimTypes.Name, user.FullName),
        new Claim(ClaimTypes.Role, user.Role)
    };

    var token = new JwtSecurityToken(
        issuer: issuer,
        audience: audience,
        claims: claims,
        expires: DateTime.UtcNow.AddHours(8),
        signingCredentials: credentials
    );

    return new JwtSecurityTokenHandler().WriteToken(token);
}

static bool IsInRole(ClaimsPrincipal user, params string[] roles)
{
    var role = user.FindFirstValue(ClaimTypes.Role);
    return role is not null && roles.Contains(role);
}

record DemoUser(int Id, string FullName, string Email, string PasswordHash, string Role, bool IsActive);
record DemoEvent(int Id, string Title, string Category, string Description, string Location, DateTime EventDate, int MaxCapacity, int BookedCount, string Status, int OrganiserId);
record DemoBooking(int Id, int EventId, int UserId, string Status, DateTime BookedAt);
record RegisterRequest(string FullName, string Email, string Password);
record LoginRequest(string Email, string Password);
record RoleUpdateRequest(string Role, bool? IsActive);
record EventCreateRequest(string Title, string Category, string Description, string Location, DateTime EventDate, int MaxCapacity);
record EventUpdateRequest(string? Title, string? Category, string? Description, string? Location, DateTime? EventDate, int MaxCapacity);