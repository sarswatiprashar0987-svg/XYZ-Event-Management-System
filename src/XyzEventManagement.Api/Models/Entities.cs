namespace XyzEventManagement.Api.Models;

public class User
{
    public int Id { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string Role { get; set; } = "Participant";
    public bool IsActive { get; set; } = true;
}

public class EventItem
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Category { get; set; } = "Workshop";
    public string Description { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public DateTime EventDate { get; set; }
    public int MaxCapacity { get; set; }
    public int BookedCount { get; set; }
    public string Status { get; set; } = "Draft";
    public int OrganiserId { get; set; }
}

public class Booking
{
    public int Id { get; set; }
    public int EventId { get; set; }
    public EventItem? Event { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public string Status { get; set; } = "Confirmed";
    public DateTime BookedAt { get; set; } = DateTime.UtcNow;
}