export function examples(origin) {
  return {
    "curl": `curl -X POST "${origin}/api/v1/instances/$GATEWAY_INSTANCE_ID/messages/text" \\
  -H "Authorization: Bearer $GATEWAY_KEY" \\
  -H "Content-Type: application/json" \\
  -d '{"to":"923001234567","text":"Hello from curl"}'`,
    "Python": `import json
import os
from urllib.request import Request, urlopen

url = os.environ["GATEWAY_URL"].rstrip("/")
instance = os.environ["GATEWAY_INSTANCE_ID"]
request = Request(
    f"{url}/api/v1/instances/{instance}/messages/text",
    data=json.dumps({"to": "923001234567", "text": "Hello from Python"}).encode(),
    headers={"Authorization": "Bearer " + os.environ["GATEWAY_KEY"],
             "Content-Type": "application/json"},
    method="POST",
)
with urlopen(request) as response:
    print(response.read().decode())`,
    ".NET (C#)": `using System.Net.Http.Headers;
using System.Net.Http.Json;

var url = Environment.GetEnvironmentVariable("GATEWAY_URL")!.TrimEnd('/');
var instance = Environment.GetEnvironmentVariable("GATEWAY_INSTANCE_ID");
using var client = new HttpClient();
client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
    "Bearer", Environment.GetEnvironmentVariable("GATEWAY_KEY"));
using var response = await client.PostAsJsonAsync(
    $"{url}/api/v1/instances/{instance}/messages/text",
    new { to = "923001234567", text = "Hello from .NET" });
Console.WriteLine(await response.Content.ReadAsStringAsync());
response.EnsureSuccessStatusCode();`,
    "Java": `import java.net.URI;
import java.net.http.*;

class SendMessage {
    public static void main(String[] args) throws Exception {
        var url = System.getenv("GATEWAY_URL");
        var instance = System.getenv("GATEWAY_INSTANCE_ID");
        var request = HttpRequest.newBuilder(
                URI.create(url + "/api/v1/instances/" + instance + "/messages/text"))
            .header("Authorization", "Bearer " + System.getenv("GATEWAY_KEY"))
            .header("Content-Type", "application/json")
            .POST(HttpRequest.BodyPublishers.ofString("""
                {"to":"923001234567","text":"Hello from Java"}
                """))
            .build();
        var response = HttpClient.newHttpClient().send(request, HttpResponse.BodyHandlers.ofString());
        System.out.println(response.statusCode() + " " + response.body());
    }
}`,
    "JavaScript (Node.js)": `const { GATEWAY_URL, GATEWAY_INSTANCE_ID, GATEWAY_KEY } = process.env;
const response = await fetch(
  GATEWAY_URL + "/api/v1/instances/" + GATEWAY_INSTANCE_ID + "/messages/text",
  {
    method: "POST",
    headers: { Authorization: "Bearer " + GATEWAY_KEY, "Content-Type": "application/json" },
    body: JSON.stringify({ to: "923001234567", text: "Hello from Node.js" })
  }
);
console.log(response.status, await response.json());`,
    "PHP": `<?php
$url = rtrim(getenv("GATEWAY_URL"), "/");
$instance = getenv("GATEWAY_INSTANCE_ID");
$ch = curl_init($url . "/api/v1/instances/" . $instance . "/messages/text");
curl_setopt_array($ch, [
    CURLOPT_POST => true,
    CURLOPT_RETURNTRANSFER => true,
    CURLOPT_HTTPHEADER => [
        "Authorization: Bearer " . getenv("GATEWAY_KEY"),
        "Content-Type: application/json"
    ],
    CURLOPT_POSTFIELDS => json_encode(["to" => "923001234567", "text" => "Hello from PHP"])
]);
$body = curl_exec($ch);
if ($body === false) { throw new RuntimeException(curl_error($ch)); }
echo curl_getinfo($ch, CURLINFO_HTTP_CODE) . " " . $body . PHP_EOL;
curl_close($ch);`,
    "Go": `package main

import (
    "fmt"
    "io"
    "net/http"
    "os"
    "strings"
    "time"
)

func main() {
    url := strings.TrimRight(os.Getenv("GATEWAY_URL"), "/")
    route := url + "/api/v1/instances/" + os.Getenv("GATEWAY_INSTANCE_ID") + "/messages/text"
    req, err := http.NewRequest("POST", route, strings.NewReader(
        \`{"to":"923001234567","text":"Hello from Go"}\`))
    if err != nil { panic(err) }
    req.Header.Set("Authorization", "Bearer " + os.Getenv("GATEWAY_KEY"))
    req.Header.Set("Content-Type", "application/json")
    client := &http.Client{Timeout: 30 * time.Second}
    response, err := client.Do(req)
    if err != nil { panic(err) }
    defer response.Body.Close()
    fmt.Println(response.Status)
    io.Copy(os.Stdout, response.Body)
}`,
    "Ruby": `require "net/http"
require "json"

base = ENV.fetch("GATEWAY_URL").sub(%r{/$}, "")
instance = ENV.fetch("GATEWAY_INSTANCE_ID")
url = URI("#{base}/api/v1/instances/#{instance}/messages/text")
request = Net::HTTP::Post.new(url)
request["Authorization"] = "Bearer #{ENV.fetch("GATEWAY_KEY")}"
request["Content-Type"] = "application/json"
request.body = { to: "923001234567", text: "Hello from Ruby" }.to_json
response = Net::HTTP.start(url.hostname, url.port, use_ssl: url.scheme == "https") do |http|
  http.request(request)
end
puts "#{response.code} #{response.body}"`
  };
}
