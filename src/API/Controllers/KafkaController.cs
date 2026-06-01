using Microsoft.AspNetCore.Mvc;
using MCProHistoryMigration.API.DTOs.Responses;
using MCProHistoryMigration.Core.Interfaces;

namespace MCProHistoryMigration.API.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
public class KafkaController(
    IKafkaAdminService kafkaAdminService,
    ILogger<KafkaController> logger) : ControllerBase
{
    /// <summary>
    /// List all Kafka topics and their message counts
    /// </summary>
    [HttpGet("topics")]
    [ApiKeyAuthorize("initiate")]
    [ProducesResponseType(typeof(KafkaTopicListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<KafkaTopicListResponse>> GetTopics()
    {
        logger.LogInformation("Fetching Kafka topic list with message counts");
        try
        {
            var topics = await kafkaAdminService.GetTopicsWithMessageCountAsync();
            return Ok(new KafkaTopicListResponse
            {
                TotalTopics = topics.Count,
                TotalMessages = topics.Sum(t => t.MessageCount),
                Topics = topics.Select(t => new KafkaTopicSummary
                {
                    TopicName = t.TopicName,
                    MessageCount = t.MessageCount,
                    PartitionCount = t.PartitionCount
                }).ToList()
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error fetching Kafka topic list");
            return StatusCode(500, "An error occurred while fetching Kafka topics");
        }
    }

    /// <summary>
    /// Delete all messages from a specific Kafka topic
    /// </summary>
    [HttpDelete("topics/{topicName}/messages")]
    [ApiKeyAuthorize("initiate")]
    [ProducesResponseType(typeof(KafkaPurgeResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<KafkaPurgeResponse>> PurgeTopicMessages(string topicName)
    {
        logger.LogInformation("Purging all messages from Kafka topic {TopicName}", topicName);
        try
        {
            await kafkaAdminService.PurgeTopicAsync(topicName);
            return Ok(new KafkaPurgeResponse
            {
                TopicName = topicName,
                Message = $"All messages purged from topic '{topicName}'",
                PurgedAt = DateTime.UtcNow
            });
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error purging messages from topic {TopicName}", topicName);
            return StatusCode(500, $"An error occurred while purging messages from topic '{topicName}'");
        }
    }
}
