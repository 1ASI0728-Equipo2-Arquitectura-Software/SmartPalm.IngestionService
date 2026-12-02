using System.Net;
using System.Net.Http.Headers;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using SmartPalm.IngestionService.Application.Services;
using SmartPalm.IngestionService.Application.Contracts;
using SmartPalm.IngestionService.Application.Exceptions;
using SmartPalm.IngestionService.Domain.Model.Commands;
using SmartPalm.IngestionService.Domain.Model.Queries;
using SmartPalm.IngestionService.Domain.Readings;
using Npgsql;
using RabbitMQ.Client;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace SmartPalm.IngestionService.API.Tests.Integration;

public class IngestionApiContainerTests : IAsyncLifetime
{
    private const string JwtKey = "ingestion-tests-signing-key-with-at-least-32-characters";
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").WithDatabase("smartpalm_ingestion").WithUsername("smartpalm_ingestion").WithPassword("tests").Build();
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:4-management-alpine").Build();
    public async Task InitializeAsync() => await Task.WhenAll(_postgres.StartAsync(), _rabbit.StartAsync());
    public async Task DisposeAsync() => await Task.WhenAll(_postgres.DisposeAsync().AsTask(), _rabbit.DisposeAsync().AsTask());

    [DockerRequiredFact, Trait("Category", "Integration")]
    public async Task DeviceEventThenRepeatedBatch_SeedsThresholdsAndIngestsExactlyOnce()
    {
        using var factory = CreateFactory(); using var client = factory.CreateClient();
        var messageId = Guid.NewGuid();
        await using var connection = await new ConnectionFactory { Uri = new Uri(_rabbit.GetConnectionString()) }.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.ExchangeDeclareAsync("smartpalm.events", ExchangeType.Topic, true, false);
        var eventQueue = await channel.QueueDeclareAsync();
        await channel.QueueBindAsync(eventQueue.QueueName, "smartpalm.events", "ingestion.sensor-readings-ingested.v1");

        var seeded = false;
        for (var attempt = 0; attempt < 10 && !seeded; attempt++)
        {
            var properties = new BasicProperties { Persistent = true, MessageId = messageId.ToString(), Type = "device.iot-device-registered.v1", ContentType = "application/json" };
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { edgeDeviceMacAddress = "AA:BB:CC:DD:EE:01", iotDeviceMacAddress = "SMART-PALM-001", plantationId = 1, ownerUserId = 42, sectorId = 7, createdAt = DateTime.UtcNow }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            await channel.BasicPublishAsync("smartpalm.events", "device.iot-device-registered.v1", false, properties, payload);
            await channel.BasicPublishAsync("smartpalm.events", "device.edge-gateway-registered.v1", false,
                new BasicProperties { Persistent = true, MessageId = Guid.NewGuid().ToString(), Type = "device.edge-gateway-registered.v1", ContentType = "application/json" },
                JsonSerializer.SerializeToUtf8Bytes(new { edgeMac = "AA:BB:CC:DD:EE:01", monitoringZoneId = 1, ownerUserId = 42, credentialHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("gateway-test-key"))), createdAt = DateTime.UtcNow }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            await channel.BasicPublishAsync("smartpalm.events", "crop.sector-assigned.v1", false,
                new BasicProperties { Persistent = true, MessageId = Guid.NewGuid().ToString(), Type = "crop.sector-assigned.v1", ContentType = "application/json" },
                JsonSerializer.SerializeToUtf8Bytes(new { payload = new { sectorId = 7, plantationId = 1, deviceMacAddress = (string?)null, name = "North", occurredAtUtc = DateTime.UtcNow } }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            await channel.BasicPublishAsync("smartpalm.events", "smartpalm.identity.subscription-activated.v1", false,
                new BasicProperties { Persistent = true, MessageId = Guid.NewGuid().ToString(), Type = "smartpalm.identity.subscription-activated.v1", ContentType = "application/json" },
                JsonSerializer.SerializeToUtf8Bytes(new
                {
                    eventId = Guid.NewGuid(),
                    payload = new { userId = 42, activatedAt = DateTime.UtcNow },
                    eventType = "smartpalm.identity.subscription-activated.v1",
                    schemaVersion = 1
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            await Task.Delay(700);
            seeded = await ScalarAsync("SELECT COUNT(*) FROM ingestion.agronomic_thresholds") == 5;
        }
        Assert.True(seeded, "Device integration event did not seed thresholds.");
        var authorized = false;
        for (var attempt = 0; attempt < 10 && !authorized; attempt++)
        {
            authorized = await ScalarAsync("SELECT COUNT(*) FROM ingestion.authorized_device_projections WHERE owner_user_id = 42") == 1
                && await ScalarAsync("SELECT COUNT(*) FROM ingestion.gateway_authorization_projections WHERE owner_user_id = 42 AND is_active") == 1
                && await ScalarAsync("SELECT COUNT(*) FROM ingestion.account_plan_projections WHERE owner_user_id = 42 AND active") == 1;
            if (!authorized) await Task.Delay(700);
        }
        Assert.True(authorized, "Ownership projections were not synchronized.");
        Assert.True(await ScalarAsync("SELECT COUNT(*) FROM ingestion.inbox_messages") >= 4);

        var syncedAt = DateTime.UtcNow;
        var body = new { devices = new[] { new { deviceMac = "smart-palm-001", readings = new[] { new { sensorType = "Temperature", measuredAt = syncedAt, value = 45.0 } } } }, syncedAt };
        client.DefaultRequestHeaders.Add("X-Gateway-Key", "gateway-test-key");
        var first = await client.PostAsJsonAsync("/api/v1/edge-gateways/aa:bb:cc:dd:ee:01/sensor-readings", body);
        var second = await client.PostAsJsonAsync("/api/v1/edge-gateways/aa:bb:cc:dd:ee:01/sensor-readings", body);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode); Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var duplicate = await second.Content.ReadFromJsonAsync<IngestionResponse>(); Assert.True(duplicate?.Duplicate);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM ingestion.sensor_readings"));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM ingestion.sensor_readings WHERE owner_user_id = 42 AND plantation_id = 1 AND sector_id = 7"));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM ingestion.ingestion_batches"));

        var published = false;
        for (var attempt = 0; attempt < 10 && !published; attempt++)
        {
            published = await ScalarAsync("SELECT COUNT(*) FROM ingestion.outbox_messages WHERE processed_on_utc IS NOT NULL") == 2;
            if (!published) await Task.Delay(700);
        }
        Assert.True(published, "Ingested and threshold-exceeded events were not published.");
        var publishedEvent = await channel.BasicGetAsync(eventQueue.QueueName, true);
        Assert.NotNull(publishedEvent);
        var eventJson = Encoding.UTF8.GetString(publishedEvent.Body.Span);
        using var ingestedEvent = JsonDocument.Parse(eventJson);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("gateway-test-key")));
        var expectedTag = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("smartpalm.ingestion.gateway-generation.v1:" + digest)));
        Assert.Equal(expectedTag, ingestedEvent.RootElement.GetProperty("generationTag").GetString());
        Assert.DoesNotContain("gateway-test-key", eventJson);
        Assert.DoesNotContain(digest, eventJson);

        await channel.BasicPublishAsync("smartpalm.events", "crop.sector-assigned.v1", false,
            new BasicProperties { Persistent = true, MessageId = Guid.NewGuid().ToString(), Type = "crop.sector-assigned.v1", ContentType = "application/json" },
            JsonSerializer.SerializeToUtf8Bytes(new { payload = new { sectorId = 8, plantationId = 1, deviceMacAddress = "smart-palm-001", name = "South", occurredAtUtc = DateTime.UtcNow } }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var assigned = false;
        for (var attempt = 0; attempt < 10 && !assigned; attempt++)
        {
            assigned = await ScalarAsync("SELECT COUNT(*) FROM ingestion.sector_device_projections WHERE sector_id = 8 AND iot_device_mac_address = 'SMART-PALM-001'") == 1
                && await ScalarAsync("SELECT COUNT(*) FROM ingestion.authorized_device_projections WHERE device_mac = 'SMART-PALM-001' AND sector_id = 8") == 1;
            if (!assigned) await Task.Delay(700);
        }
        Assert.True(assigned, "Crop sector assignment did not synchronize both projections.");
    }

    [DockerRequiredFact, Trait("Category", "Integration")]
    public async Task ProtectedHistory_WithoutJwt_ReturnsUnauthorized()
    {
        using var factory = CreateFactory(); using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/devices/SMART-PALM-001/sensor-readings")).StatusCode);
    }

    [DockerRequiredFact, Trait("Category", "Integration")]
    public async Task CropAffiliations_ControlThresholdAccess_AndPreserveRoleBoundaries()
    {
        using var factory = CreateFactory(); using var client = factory.CreateClient();
        await using var connection = await new ConnectionFactory { Uri = new Uri(_rabbit.GetConnectionString()) }.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.ExchangeDeclareAsync("smartpalm.events", ExchangeType.Topic, true, false);
        async Task Publish(string type, object payload)
        {
            await channel.BasicPublishAsync("smartpalm.events", type, false,
                new BasicProperties { Persistent = true, MessageId = Guid.NewGuid().ToString(), Type = type, ContentType = "application/json" },
                JsonSerializer.SerializeToUtf8Bytes(new { payload }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }
        for (var i = 0; i < 10 && await ScalarAsync("SELECT COUNT(*) FROM ingestion.agronomic_thresholds") != 5; i++)
        {
            await Publish("device.iot-device-registered.v1", new { edgeDeviceMacAddress = "GATEWAY-1", iotDeviceMacAddress = "DEVICE-1", plantationId = 1, ownerUserId = 42, sectorId = 7, createdAt = DateTime.UtcNow });
            await Publish("smartpalm.identity.subscription-activated.v1", new { userId = 42, activatedAt = DateTime.UtcNow });
            await Task.Delay(700);
        }
        Assert.Equal(5, await ScalarAsync("SELECT COUNT(*) FROM ingestion.agronomic_thresholds"));
        for (var i = 0; i < 10 && await ScalarAsync("SELECT COUNT(*) FROM ingestion.account_plan_projections WHERE owner_user_id = 42 AND active") != 1; i++)
        {
            await Publish("smartpalm.identity.subscription-activated.v1", new { userId = 42, activatedAt = DateTime.UtcNow });
            await Task.Delay(700);
        }
        await Publish("smartpalm.identity.subscription-activated.v1", new { userId = 43, activatedAt = DateTime.UtcNow });
        for (var i = 0; i < 10 && await ScalarAsync("SELECT COUNT(*) FROM ingestion.account_plan_projections WHERE owner_user_id = 43 AND active") != 1; i++) await Task.Delay(500);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM ingestion.account_plan_projections WHERE owner_user_id = 43 AND active"));
        using (var scope = factory.Services.CreateScope())
        {
            var queries = scope.ServiceProvider.GetRequiredService<IngestionQueryService>();
            var commands = scope.ServiceProvider.GetRequiredService<IngestionCommandService>();
            Assert.Equal(5, (await queries.HandleAsync(new GetDeviceThresholdsQuery(42, "DEVICE-1"), CancellationToken.None)).Count);
            var command = new UpdateAgronomicThresholdCommand("DEVICE-1", SensorType.Temperature, 5, 35, "Owner update");
            await commands.UpdateThresholdAsync(command, 42, CancellationToken.None);
            await Assert.ThrowsAsync<ForbiddenAccessException>(() => queries.HandleAsync(new GetDeviceThresholdsQuery(43, "DEVICE-1"), CancellationToken.None));
            await Assert.ThrowsAsync<ForbiddenAccessException>(() => commands.UpdateThresholdAsync(command, 43, CancellationToken.None));
        }
        const string url = "/api/v1/devices/DEVICE-1/thresholds";
        var patch = new { type = "Temperature", min = 5.0, max = 35.0, description = "Updated" };
        void Authenticate(long id, string role)
        {
            var jwt = new JwtSecurityToken("smartpalm.identity.tests", "smartpalm.clients.tests",
                new[] { new Claim("sub", id.ToString()), new Claim("role", role) }, expires: DateTime.UtcNow.AddMinutes(5),
                signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtKey)), SecurityAlgorithms.HmacSha256));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
        }
        Authenticate(100, "Administrator");
        var beforeDeniedPatch = await client.GetStringAsync(url);
        Authenticate(99, "Agronomist");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PatchAsJsonAsync(url, patch)).StatusCode);
        Authenticate(100, "Administrator");
        Assert.Equal(beforeDeniedPatch, await client.GetStringAsync(url));
        Authenticate(99, "Agronomist");
        for (var i = 0; i < 8; i++)
        {
            await Publish("crop.agronomist-affiliated.v1", new { affiliationId = 12, agronomistId = 99, plantationId = 1, occurredAtUtc = DateTime.UtcNow });
            await Task.Delay(500);
            if ((await client.GetAsync(url)).StatusCode == HttpStatusCode.OK) break;
        }
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync(url, patch)).StatusCode);
        var values = await client.GetFromJsonAsync<ThresholdResponse[]>(url);
        Assert.Contains(values!, value => value.Type == "Temperature" && value.Min == 5 && value.Max == 35 && value.Description == "Updated");
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM ingestion.account_plan_projections WHERE owner_user_id = 99"));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM ingestion.agronomist_plantation_projections WHERE agronomist_id = 99 AND plantation_id = 1 AND active"));
        Authenticate(42, "PalmGrower");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PatchAsJsonAsync(url, patch)).StatusCode);
        Authenticate(100, "Administrator");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync(url, patch)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/admin/devices/DEVICE-1/thresholds")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync("/api/v1/admin/devices/DEVICE-1/thresholds", patch)).StatusCode);
        Authenticate(99, "Agronomist");
        for (var i = 0; i < 8; i++)
        {
            await Publish("crop.agronomist-detached.v1", new { agronomistId = 99, plantationId = 1, occurredAtUtc = DateTime.UtcNow });
            await Task.Delay(500);
            if ((await client.GetAsync(url)).StatusCode == HttpStatusCode.Forbidden) break;
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PatchAsJsonAsync(url, patch)).StatusCode);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM ingestion.agronomist_plantation_projections WHERE agronomist_id = 99 AND plantation_id = 1 AND active"));
    }

    private WebApplicationFactory<Program> CreateFactory() => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing"); builder.UseSetting("ConnectionStrings:IngestionDatabase", _postgres.GetConnectionString());
        builder.UseSetting("Jwt:Issuer", "smartpalm.identity.tests"); builder.UseSetting("Jwt:Audience", "smartpalm.clients.tests"); builder.UseSetting("Jwt:Key", JwtKey);
        builder.UseSetting("RabbitMq:Enabled", "true"); builder.UseSetting("RabbitMq:Uri", _rabbit.GetConnectionString()); builder.UseSetting("RabbitMq:Queue", "smartpalm.ingestion.tests");
    });
    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_postgres.GetConnectionString()); await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection); return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}
