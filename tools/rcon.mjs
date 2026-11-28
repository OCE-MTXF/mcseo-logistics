// 极简 RCON 客户端：node tools/rcon.mjs "命令1" "命令2" ...
// 依赖环境变量 RCON_HOST / RCON_PORT / RCON_PASSWORD，默认 127.0.0.1:25575 / logistics123
import net from "node:net";

const host = process.env.RCON_HOST || "127.0.0.1";
const port = Number(process.env.RCON_PORT || 25575);
const password = process.env.RCON_PASSWORD || "logistics123";
const commands = process.argv.slice(2);

if (commands.length === 0) {
  console.error("用法: node tools/rcon.mjs \"命令1\" \"命令2\" ...");
  process.exit(2);
}

let nextId = 1;

function packet(id, type, body) {
  const payload = Buffer.from(body, "utf8");
  const buf = Buffer.alloc(14 + payload.length);
  buf.writeInt32LE(10 + payload.length, 0);
  buf.writeInt32LE(id, 4);
  buf.writeInt32LE(type, 8);
  payload.copy(buf, 12);
  buf.writeInt16LE(0, 12 + payload.length);
  return buf;
}

const socket = net.connect({ host, port });
let buffer = Buffer.alloc(0);
const queue = [];
let authed = false;

socket.on("error", (err) => {
  console.error(`RCON 连接失败: ${err.message}`);
  process.exit(1);
});

socket.on("connect", () => {
  socket.write(packet(nextId++, 3, password));
});

socket.on("data", (chunk) => {
  buffer = Buffer.concat([buffer, chunk]);
  for (;;) {
    if (buffer.length < 4) return;
    const size = buffer.readInt32LE(0);
    if (buffer.length < size + 4) return;
    const id = buffer.readInt32LE(4);
    const body = buffer.subarray(12, 4 + size - 2).toString("utf8");
    buffer = buffer.subarray(size + 4);

    if (!authed) {
      if (id === -1) {
        console.error("RCON 认证失败");
        process.exit(1);
      }
      authed = true;
      queue.shift()?.resolve();
      return;
    }
    if (queue.length > 0) queue.shift().resolve(body);
  }
});

function send(command) {
  return new Promise((resolve) => {
    queue.push({ resolve });
    socket.write(packet(nextId++, 2, command));
  });
}

(async () => {
  await new Promise((resolve) => {
    queue.push({ resolve });
    const wait = setInterval(() => {
      if (authed) {
        clearInterval(wait);
        resolve();
      }
    }, 20);
  });

  for (const command of commands) {
    const response = await send(command);
    console.log(`> ${command}`);
    if (response && response.trim()) console.log(response.trim());
  }
  socket.end();
})();