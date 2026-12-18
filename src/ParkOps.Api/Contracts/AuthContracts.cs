namespace ParkOps.Api.Contracts;

public sealed record LoginDto(string Username, string Password);

public sealed record TokenDto(string AccessToken, DateTime ExpiresAtUtc, string Role, string DisplayName);
