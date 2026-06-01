namespace MCProHistoryMigration.Core.Models.DataHubMappingModel
{
    public class CommonModel
    {
        public string? ExternalId { get; set; }
        public int? ClientId { get; set; }
        public Guid MdpClientId { get; set; }
        public string? CustomerType { get; set; }
        public string? EntityStatus { get; set; }
    }
}
