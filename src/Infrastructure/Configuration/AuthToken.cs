namespace MCProHistoryMigration.Infrastructure.Configuration
{
    public class AuthToken
    {
        public string AccessToken { get; set; } = string.Empty;
        public string TokenType { get; set; } = "Bearer";
        public DateTime ExpiresAt { get; set; }

        public string AuthorizationHeaderValue => $"{TokenType} {AccessToken}";

        public bool IsExpired => DateTime.UtcNow >= ExpiresAt.AddMinutes(-5); //5-minute buffer
    }
}
