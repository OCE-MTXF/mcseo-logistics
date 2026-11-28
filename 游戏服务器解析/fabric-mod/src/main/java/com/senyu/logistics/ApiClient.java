package com.senyu.logistics;

import com.google.gson.Gson;
import com.google.gson.GsonBuilder;

import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.time.Instant;
import java.util.HexFormat;
import java.util.List;
import java.util.UUID;

/** Signed HTTP client for the cloud container-scan endpoint. */
public final class ApiClient {
    private static final Gson GSON = new GsonBuilder().disableHtmlEscaping().create();

    public ScanModels.UploadResult upload(ModConfig config, String channelId, String dimension,
                                          List<ScanModels.ContainerRecord> records) throws Exception {
        ScanModels.UploadPayload payload = new ScanModels.UploadPayload();
        payload.serverId = config.serverId;
        payload.scanId = UUID.randomUUID().toString().replace("-", "");
        payload.channelId = channelId;
        payload.dimension = dimension;
        payload.capturedAt = Instant.now().toString();
        payload.records = records;
        return post(config, "/api/game/container-scan", GSON.toJson(payload));
    }

    public ScanModels.UploadResult heartbeat(ModConfig config) throws Exception {
        String body = GSON.toJson(new HeartbeatBody(config.serverId, "senyu-fabric-1.0.0", null));
        return post(config, "/api/game/heartbeat", body);
    }

    public BotTaskModels.BotTask nextBotTask(ModConfig config) throws Exception {
        if (config.botToken == null || config.botToken.isBlank()) return null;
        HttpClient client = HttpClient.newBuilder()
                .connectTimeout(Duration.ofSeconds(Math.max(3, config.requestTimeoutSeconds)))
                .build();
        HttpRequest request = HttpRequest.newBuilder(URI.create(
                        config.apiBaseUrl.replaceAll("/+$", "") + "/api/bot/tasks/next"))
                .timeout(Duration.ofSeconds(Math.max(5, config.requestTimeoutSeconds)))
                .header("Authorization", "Bearer " + config.botToken)
                .GET()
                .build();
        HttpResponse<String> response = client.send(request, HttpResponse.BodyHandlers.ofString(StandardCharsets.UTF_8));
        if (response.statusCode() == 204 || response.statusCode() == 404) return null;
        if (response.statusCode() < 200 || response.statusCode() >= 300) {
            throw new IllegalStateException("bot task HTTP " + response.statusCode() + ": " + response.body());
        }
        if (response.body() == null || response.body().isBlank()) return null;
        return GSON.fromJson(response.body(), BotTaskModels.BotTask.class);
    }

    public void sendBotStatus(ModConfig config, String taskId, String status, String reason) throws Exception {
        String body = GSON.toJson(new BotTaskModels.BotStatusBody(status, reason));
        HttpClient client = HttpClient.newBuilder()
                .connectTimeout(Duration.ofSeconds(Math.max(3, config.requestTimeoutSeconds)))
                .build();
        HttpRequest request = HttpRequest.newBuilder(URI.create(
                        config.apiBaseUrl.replaceAll("/+$", "") + "/api/bot/tasks/" + taskId + "/status"))
                .timeout(Duration.ofSeconds(Math.max(5, config.requestTimeoutSeconds)))
                .header("Content-Type", "application/json; charset=utf-8")
                .header("Authorization", "Bearer " + config.botToken)
                .POST(HttpRequest.BodyPublishers.ofString(body, StandardCharsets.UTF_8))
                .build();
        HttpResponse<String> response = client.send(request, HttpResponse.BodyHandlers.ofString(StandardCharsets.UTF_8));
        if (response.statusCode() < 200 || response.statusCode() >= 300) {
            throw new IllegalStateException("bot status HTTP " + response.statusCode() + ": " + response.body());
        }
    }

    private ScanModels.UploadResult post(ModConfig config, String path, String body) throws Exception {
        byte[] bodyBytes = body.getBytes(StandardCharsets.UTF_8);
        String timestamp = Long.toString(Instant.now().getEpochSecond());
        String nonce = UUID.randomUUID().toString().replace("-", "");
        String signature = sign(config.serverKey, timestamp + "\n" + nonce + "\n", bodyBytes);

        String url = config.apiBaseUrl.replaceAll("/+$", "") + path;
        HttpClient client = HttpClient.newBuilder()
                .connectTimeout(Duration.ofSeconds(Math.max(3, config.requestTimeoutSeconds)))
                .build();
        HttpRequest request = HttpRequest.newBuilder(URI.create(url))
                .timeout(Duration.ofSeconds(Math.max(5, config.requestTimeoutSeconds)))
                .header("Content-Type", "application/json; charset=utf-8")
                .header("X-Server-Id", config.serverId)
                .header("X-Timestamp", timestamp)
                .header("X-Nonce", nonce)
                .header("X-Signature", signature)
                .POST(HttpRequest.BodyPublishers.ofByteArray(bodyBytes))
                .build();

        HttpResponse<String> response = client.send(request, HttpResponse.BodyHandlers.ofString(StandardCharsets.UTF_8));
        return new ScanModels.UploadResult(response.statusCode() >= 200 && response.statusCode() < 300,
                response.statusCode(), response.body());
    }

    private record HeartbeatBody(String serverId, String version, String projectionFile) {
    }

    private static String sign(String key, String prefix, byte[] body) throws Exception {
        Mac mac = Mac.getInstance("HmacSHA256");
        mac.init(new SecretKeySpec(key.getBytes(StandardCharsets.UTF_8), "HmacSHA256"));
        mac.update(prefix.getBytes(StandardCharsets.UTF_8));
        mac.update(body);
        return HexFormat.of().formatHex(mac.doFinal());
    }
}
