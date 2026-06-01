using MCProHistoryMigration.Core.Models.Datahub.GraphQL;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.EntityEnrichment.DataHub.GraphQL;

/// <summary>
/// Builder for DataHub GraphQL queries
/// </summary>
public class GraphQLQueryBuilder
{
    /// <summary>
    /// Build PersonsV1 query with flexible filtering
    /// Supports both exact match (eq) and partial match (contains) for names
    /// </summary>
    public static GraphQLRequest BuildPersonsV1Query(
        PersonV1Filter filter,
        PersonV1SortField sortField = PersonV1SortField.FIRST_NAME,
        SortDirection sortDirection = SortDirection.ASC,
        bool includeTotalCount = true,
     int? first = null,
        int? skip = null,
        bool useExactMatch = false)  // NEW: Control exact vs partial match
    {
        var query = @"
            query PersonsV1(
                $firstNameEq: String
                $lastNameEq: String
                $emailEq: String
                $externalKey: String
                $clientId: String
                $sortField: PersonSortField = FIRST_NAME
                $sortDirection: SortEnumType = ASC
                $includeTotalCount: Boolean = true
                $take: Int
                $skip: Int
            ) {
                personsV1(
                    source: OPEN_SEARCH
                    personV1Filter: {
                        firstName: { eq: $firstNameEq }
                        lastName: { eq: $lastNameEq }
                        contactInformation: {
                            emails: {
                                any: {
                                    emailAddress: { eq: $emailEq }
                                }
                            }
                        }
                        provenance: {
                            externalKey: { eq: $externalKey }
                            clientId: { eq: $clientId }
                        }
                    }
                    personV1Sort: {
                        field: $sortField
                        direction: $sortDirection
                    }
                    pagingArgs: {
                        includeTotalCount: $includeTotalCount
                        take: $take
                        skip: $skip
                    }
                ) {
                    items {
                        id
                        firstName
                        lastName
                        contactInformation {
                            emails {
                                type
                                emailAddress
                            }
                            phoneNumbers {
                                type
                                number
                                isPrimary
                            }
                        }
                        provenance {
                            productId
                            externalKey
                            clientId
                        }
                    }
                    totalCount
                }
            }";
        var variables = new Dictionary<string, object>();

        // Add filter variables based on useExactMatch flag
        if (!string.IsNullOrWhiteSpace(filter.FirstNameContains))
        {
            if (useExactMatch)
                variables["firstNameEq"] = filter.FirstNameContains;
            else
                variables["firstNameContains"] = filter.FirstNameContains;
        }

        if (!string.IsNullOrWhiteSpace(filter.LastNameContains))
        {
            if (useExactMatch)
                variables["lastNameEq"] = filter.LastNameContains;
            else
                variables["lastNameContains"] = filter.LastNameContains;
        }

        if (!string.IsNullOrWhiteSpace(filter.EmailEq))
            variables["emailEq"] = filter.EmailEq;

        if (!string.IsNullOrWhiteSpace(filter.ClientId))
            variables["clientId"] = filter.ClientId;

        // Add sort and paging variables
        variables["sortField"] = sortField.ToString();
        variables["sortDirection"] = sortDirection.ToString();
        variables["includeTotalCount"] = includeTotalCount;

        if (first.HasValue)
            variables["take"] = first.Value;

        if (skip.HasValue)
            variables["skip"] = skip.Value;

        return new GraphQLRequest
        {
            Query = query,
            Variables = variables,
            OperationName = "PersonsV1"
        };
    }

    /// <summary>
    /// Build simple person lookup query by external key and client ID
    /// </summary>
    public static GraphQLRequest BuildPersonLookupQuery(PersonDataHubModel personDetails, string clientId)
    {
        return BuildPersonsV1Query(
            new PersonV1Filter
            {
                FirstNameContains = personDetails.FirstName,
                LastNameContains = personDetails.LastName,
                EmailEq = personDetails.PrimaryEmail ?? string.Empty,
                ClientId = clientId
            },
             sortField: PersonV1SortField.FIRST_NAME,
            sortDirection: SortDirection.ASC,
            includeTotalCount: false,
            first: 1,
            useExactMatch: true
        );
    }

    /// <summary>
    /// Build person lookup by exact first and last name match
    /// </summary>
    public static GraphQLRequest BuildPersonLookupByNameQuery(
        string firstName,
        string lastName,
  string clientId,
        string? email = null)
    {
        var filter = new PersonV1Filter
        {
            FirstNameContains = firstName,  // Will be used as exact match
            LastNameContains = lastName,    // Will be used as exact match
            ClientId = clientId
        };

        if (!string.IsNullOrWhiteSpace(email))
            filter.EmailEq = email;

        return BuildPersonsV1Query(
       filter,
              sortField: PersonV1SortField.FIRST_NAME,
              sortDirection: SortDirection.ASC,
            includeTotalCount: true,
              first: 10,
           useExactMatch: true  // Use exact match for names
            );
    }

    /// <summary>
    /// Build person search by email
    /// </summary>
    public static GraphQLRequest BuildPersonSearchByEmailQuery(string email, string? clientId = null)
    {
        return BuildPersonsV1Query(
 new PersonV1Filter
 {
     EmailEq = email,
     ClientId = clientId
 },
      sortField: PersonV1SortField.FIRST_NAME,
            sortDirection: SortDirection.ASC,
 includeTotalCount: true,
     useExactMatch: false
      );
    }

    /// <summary>
    /// Build person search by name (partial match)
    /// </summary>
    public static GraphQLRequest BuildPersonSearchByNameQuery(
        string? firstName = null,
        string? lastName = null,
    string? clientId = null,
   int? maxResults = 100)
    {
        return BuildPersonsV1Query(
    new PersonV1Filter
    {
        FirstNameContains = firstName,
        LastNameContains = lastName,
        ClientId = clientId
    },
  sortField: PersonV1SortField.LAST_NAME,
 sortDirection: SortDirection.ASC,
            includeTotalCount: true,
            first: maxResults,
useExactMatch: false  // Use partial match (contains)
  );
    }
}
