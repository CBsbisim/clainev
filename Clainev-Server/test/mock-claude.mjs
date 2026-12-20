// Fake Claude Messages API. First call → tool_use; after a tool_result → final text.
import http from "node:http";
import fs from "node:fs";
http.createServer((req, res) => {
  let body = "";
  req.on("data", c => (body += c));
  req.on("end", () => {
    const b = JSON.parse(body);
    fs.writeFileSync("./test/last-upstream.json", JSON.stringify({ headers: req.headers, body: b }, null, 2));
    const last = b.messages[b.messages.length - 1];
    const afterTool = Array.isArray(last.content) && last.content.some(c => c.type === "tool_result");
    res.writeHead(200, { "content-type": "application/json" });
    res.end(JSON.stringify(afterTool
      ? { id: "msg_2", type: "message", role: "assistant", stop_reason: "end_turn",
          content: [{ type: "text", text: "粉色主题已换好 🌸" }],
          usage: { input_tokens: 2100, output_tokens: 20, cache_creation_input_tokens: 0, cache_read_input_tokens: 0 } }
      : { id: "msg_1", type: "message", role: "assistant", stop_reason: "tool_use",
          content: [{ type: "tool_use", id: "toolu_1", name: "set_theme", input: { accent_color: "#FF8CC8" } }],
          usage: { input_tokens: 2000, output_tokens: 300, cache_creation_input_tokens: 1000, cache_read_input_tokens: 5000 } }));
  });
}).listen(8799, "127.0.0.1", () => console.log("mock claude on 8799"));
