using Microsoft.Extensions.Options;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Models.Datahub.GraphQL;
using MCProHistoryMigration.EntityEnrichment.DataHub.GraphQL;
using MCProHistoryMigration.EntityEnrichment.DataHub.Interfaces;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.EntityEnrichment.Helpers
{
    public class PersonDeduplication
    {
        private readonly ILogger<PersonDeduplication> _logger;
        private readonly IOAuth2TokenService _tokenService;
        private readonly IDataHubService _dataHubService;

        public PersonDeduplication(
          ILogger<PersonDeduplication> logger,
            IOAuth2TokenService tokenService,
            IDataHubService dataHubService,
            IOptions<ProductConfig>? productConfig = null)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _tokenService = tokenService ?? throw new ArgumentNullException(nameof(tokenService));
            _dataHubService = dataHubService ?? throw new ArgumentNullException(nameof(dataHubService));
        }

        /// <summary>
        /// Find person by first name, last name, and email address using GraphQL.
        /// </summary>
        public async Task<PersonV1Item?> FindPersonByNameAndEmailAsync(
            PersonDataHubModel personDetails,
            string mdpClientId,
        CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(personDetails);

            try
            {
                _logger.LogInformation(
    "Finding person by external key - ExternalKey: {ExternalKey}, ClientId: {ClientId}",
                    personDetails.ExternalId, mdpClientId);

                var graphQLRequest = GraphQLQueryBuilder.BuildPersonLookupQuery(personDetails, mdpClientId);

                var response = await _dataHubService.ExecuteGraphQLQueryAsync<PersonsV1Response>(
                     graphQLRequest,
                      cancellationToken).ConfigureAwait(false);

                if (response.HasErrors)
                {
                    var errorMessages = response.Errors?.Select(e => e.Message) ?? [];
                    _logger.LogError(
                       "GraphQL person lookup returned errors: {Errors}",
                               string.Join("; ", errorMessages));
                    return null;
                }

                var person = response.Data?.PersonsV1?.Items?.FirstOrDefault();

                if (person != null)
                {
                    _logger.LogInformation(
                        "Found person - Id: {Id}, Name: {FirstName} {LastName}",
                        person.Id, person.FirstName, person.LastName);
                }
                else
                {
                    _logger.LogWarning(
                           "Person not found - ExternalKey: {ExternalKey}, ClientId: {ClientId}",
                             personDetails.ExternalId, mdpClientId);
                }

                return person;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                "Error finding person by external key - ExternalKey: {ExternalKey}",
                   personDetails.ExternalId);
                return null;
            }
        }
    }
}
