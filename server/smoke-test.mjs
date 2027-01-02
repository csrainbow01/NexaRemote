import crypto from "node:crypto";
import https from "node:https";
import tls from "node:tls";

const baseUrl = new URL(process.env.NEXA_REMOTE_TEST_URL ?? "https://localhost:7443");
if (baseUrl.hostname !== "localhost" || baseUrl.protocol !== "https:") {
  throw new Error("The smoke test only permits the local HTTPS development server.");
}

const agent = new https.Agent({ rejectUnauthorized: false });

function request(path, method = "GET", body, token, expectedStatus = 200) {
  return new Promise((resolve, reject) => {
    const data = body ? Buffer.from(JSON.stringify(body)) : undefined;
    const request = https.request(new URL(path, baseUrl), {
      method,
      agent,
      headers: {
        ...(data ? { "content-type": "application/json", "content-length": data.length } : {}),
        ...(token ? { authorization: `Bearer ${token}` } : {}),
      },
    }, (response) => {
      const chunks = [];
      response.on("data", (chunk) => chunks.push(chunk));
      response.on("end", () => {
        const text = Buffer.concat(chunks).toString("utf8");
        let value;
        try {
          value = text ? JSON.parse(text) : null;
        } catch {
          value = text;
        }
        if (response.statusCode !== expectedStatus) {
          reject(new Error(`${method} ${path}: expected ${expectedStatus}, received ${response.statusCode}: ${JSON.stringify(value)}`));
          return;
        }
        resolve(value);
      });
    });
    request.on("error", reject);
    if (data) request.write(data);
    request.end();
  });
}

function createDeviceIdentity() {
  const keyPair = crypto.generateKeyPairSync("ec", { namedCurve: "prime256v1" });
  const publicKey = keyPair.publicKey.export({ type: "spki", format: "der" });
  const fingerprint = crypto.createHash("sha256").update(publicKey).digest("hex").toUpperCase();
  return { ...keyPair, publicKey, fingerprint };
}

function signProof(keyPair, purpose, challenge, resource) {
  const payload = `${purpose}\n${challenge.value}\n${resource}`;
  return crypto.sign("sha256", Buffer.from(payload, "utf8"), {
    key: keyPair.privateKey,
    dsaEncoding: "ieee-p1363",
  }).toString("base64");
}

class SocketReader {
  constructor(socket) {
    this.buffer = Buffer.alloc(0);
    this.error = null;
    this.waiters = [];
    socket.on("data", (chunk) => {
      this.buffer = Buffer.concat([this.buffer, chunk]);
      this.waiters.shift()?.();
    });
    socket.on("error", (error) => {
      this.error = error;
      while (this.waiters.length) this.waiters.shift()(error);
    });
    socket.on("end", () => {
      this.error ??= new Error("WebSocket connection closed unexpectedly.");
      while (this.waiters.length) this.waiters.shift()(this.error);
    });
  }

  async readBytes(count, timeoutMs = 10000) {
    while (this.buffer.length < count) {
      if (this.error) throw this.error;
      await new Promise((resolve, reject) => {
        const waiter = (error) => {
          clearTimeout(timeout);
          this.waiters = this.waiters.filter((value) => value !== waiter);
          error ? reject(error) : resolve();
        };
        const timeout = setTimeout(
          () => waiter(new Error("Timed out reading local WebSocket data.")),
          timeoutMs,
        );
        this.waiters.push(waiter);
      });
    }
    const data = this.buffer.subarray(0, count);
    this.buffer = this.buffer.subarray(count);
    return data;
  }

  async readUntil(delimiter) {
    let response = "";
    while (!response.endsWith(delimiter)) {
      response += (await this.readBytes(1)).toString("latin1");
    }
    return response;
  }
}

async function openLocalWebSocket(path, token) {
  const port = Number(baseUrl.port || 443);
  const socket = tls.connect({
    host: baseUrl.hostname,
    port,
    servername: baseUrl.hostname,
    rejectUnauthorized: false,
  });
  await new Promise((resolve, reject) => {
    socket.once("secureConnect", resolve);
    socket.once("error", reject);
  });
  const reader = new SocketReader(socket);
  const key = crypto.randomBytes(16).toString("base64");
  const url = new URL(path, baseUrl);
  socket.write([
    `GET ${url.pathname}${url.search} HTTP/1.1`,
    `Host: ${baseUrl.host}`,
    "Upgrade: websocket",
    "Connection: Upgrade",
    `Sec-WebSocket-Key: ${key}`,
    "Sec-WebSocket-Version: 13",
    ...(token ? [`Authorization: Bearer ${token}`] : []),
    "",
    "",
  ].join("\r\n"));
  const response = await reader.readUntil("\r\n\r\n");
  if (!response.startsWith("HTTP/1.1 101 ")) {
    socket.destroy();
    throw new Error(`Local WebSocket upgrade failed: ${response.split("\r\n")[0]}`);
  }

  return {
    sendFrame(opcode, payload) {
      const mask = crypto.randomBytes(4);
      const length = payload.length;
      let header;
      if (length < 126) {
        header = Buffer.from([0x80 | opcode, 0x80 | length]);
      } else if (length <= 0xffff) {
        header = Buffer.alloc(4);
        header[0] = 0x80 | opcode;
        header[1] = 0x80 | 126;
        header.writeUInt16BE(length, 2);
      } else {
        header = Buffer.alloc(10);
        header[0] = 0x80 | opcode;
        header[1] = 0x80 | 127;
        header.writeBigUInt64BE(BigInt(length), 2);
      }
      const masked = Buffer.from(payload);
      for (let index = 0; index < masked.length; index += 1) {
        masked[index] ^= mask[index % mask.length];
      }
      socket.write(Buffer.concat([header, mask, masked]));
    },
    async receiveFrame(timeoutMs = 10000) {
      const header = await reader.readBytes(2, timeoutMs);
      const opcode = header[0] & 0x0f;
      let length = header[1] & 0x7f;
      if (length === 126) {
        length = (await reader.readBytes(2, timeoutMs)).readUInt16BE();
      } else if (length === 127) {
        const largeLength = (await reader.readBytes(8, timeoutMs)).readBigUInt64BE();
        if (largeLength > BigInt(Number.MAX_SAFE_INTEGER)) {
          throw new Error("Received WebSocket frame is too large.");
        }
        length = Number(largeLength);
      }
      if (header[1] & 0x80) throw new Error("Server WebSocket frames must not be masked.");
      return { opcode, payload: await reader.readBytes(length, timeoutMs) };
    },
    close() {
      this.sendFrame(0x8, Buffer.from([0x03, 0xe8]));
      socket.end();
    },
  };
}

async function expectControlState(socket, expected, label) {
  const frame = await socket.receiveFrame();
  if (frame.opcode !== 0x1) {
    throw new Error(`${label}: expected a control text frame, received opcode ${frame.opcode}.`);
  }
  let message;
  try {
    message = JSON.parse(frame.payload.toString("utf8"));
  } catch {
    throw new Error(`${label}: control message was not valid JSON.`);
  }
  if (message.type !== "control" || message.enabled !== expected) {
    throw new Error(`${label}: expected control enabled=${expected}, received ${JSON.stringify(message)}.`);
  }
}

async function expectNoFrame(socket, timeoutMs, label) {
  try {
    const frame = await socket.receiveFrame(timeoutMs);
    throw new Error(`${label}: expected no input relay, received opcode ${frame.opcode}.`);
  } catch (error) {
    if (!error.message.includes("Timed out reading local WebSocket data.")) {
      throw error;
    }
  }
}

async function expectSocketClosed(socket, timeoutMs, label) {
  let frame;
  try {
    frame = await socket.receiveFrame(timeoutMs);
  } catch (error) {
    if (String(error?.message ?? error).includes("Timed out reading local WebSocket data.")) {
      throw new Error(`${label}: expected the relay to close the socket.`);
    }
    return;
  }
  if (frame.opcode !== 0x8) {
    throw new Error(`${label}: expected a close frame, received opcode ${frame.opcode}.`);
  }
}

async function exerciseDataChannel(hostSocket, controllerSocket, label) {
  const id = crypto.randomUUID();
  const offer = Buffer.from(JSON.stringify({
    type: "file-offer",
    id,
    name: "smoke-test.txt",
    size: 11,
  }));
  hostSocket.sendFrame(0x1, offer);
  const relayedOffer = await controllerSocket.receiveFrame();
  if (relayedOffer.opcode !== 0x1 || !relayedOffer.payload.equals(offer)) {
    throw new Error(`${label}: the file offer was not relayed to the Controller.`);
  }
  const transferId = crypto.randomBytes(16);
  const chunk = Buffer.concat([transferId, Buffer.from("hello world")]);
  hostSocket.sendFrame(0x2, chunk);
  const relayedChunk = await controllerSocket.receiveFrame();
  if (relayedChunk.opcode !== 0x2 || !relayedChunk.payload.equals(chunk)) {
    throw new Error(`${label}: the file chunk was not relayed to the Controller.`);
  }
  const ack = Buffer.from(JSON.stringify({ type: "file-ack", id, ok: true }));
  controllerSocket.sendFrame(0x1, ack);
  const relayedAck = await hostSocket.receiveFrame();
  if (relayedAck.opcode !== 0x1 || !relayedAck.payload.equals(ack)) {
    throw new Error(`${label}: the file acknowledgement was not relayed to the Host.`);
  }
  const chunkAck = Buffer.from(JSON.stringify({
    type: "file-chunk-ack",
    id,
    index: 3,
  }));
  controllerSocket.sendFrame(0x1, chunkAck);
  const relayedChunkAck = await hostSocket.receiveFrame();
  if (relayedChunkAck.opcode !== 0x1 || !relayedChunkAck.payload.equals(chunkAck)) {
    throw new Error(`${label}: the file chunk acknowledgement was not relayed to the Host.`);
  }
  const ping = Buffer.from(JSON.stringify({ type: "data-ping" }));
  hostSocket.sendFrame(0x1, ping);
  const relayedPing = await controllerSocket.receiveFrame();
  if (relayedPing.opcode !== 0x1 || !relayedPing.payload.equals(ping)) {
    throw new Error(`${label}: data-ping was not relayed to the Controller.`);
  }
  const pong = Buffer.from(JSON.stringify({ type: "data-pong" }));
  controllerSocket.sendFrame(0x1, pong);
  const relayedPong = await hostSocket.receiveFrame();
  if (relayedPong.opcode !== 0x1 || !relayedPong.payload.equals(pong)) {
    throw new Error(`${label}: data-pong was not relayed to the Host.`);
  }
  const clipboardFiles = Buffer.from(JSON.stringify({
    type: "clipboard-files",
    batchId: crypto.randomUUID(),
    files: [crypto.randomUUID(), crypto.randomUUID()],
  }));
  controllerSocket.sendFrame(0x1, clipboardFiles);
  const relayedClipboardFiles = await hostSocket.receiveFrame();
  if (relayedClipboardFiles.opcode !== 0x1 || !relayedClipboardFiles.payload.equals(clipboardFiles)) {
    throw new Error(`${label}: clipboard-files was not relayed to the Host.`);
  }
}

function delay(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function terminalPayload(type, terminalId, fields = {}) {
  return Buffer.from(JSON.stringify({ type, terminalId, ...fields }));
}

function terminalStartPayload(
  terminalId,
  shell = "powershell",
  cols = 120,
  rows = 40,
) {
  return terminalPayload("terminal-start", terminalId, { shell, cols, rows });
}

async function openSessionPair({
  sessionId,
  endpoint,
  host,
  controller,
  token,
  apiPrefix = "/api",
}) {
  async function socketUrl(role, identity) {
    const challenge = await request(`${apiPrefix}/challenges`, "POST", undefined, token);
    const fingerprint = identity.fingerprint;
    const signature = signProof(
      identity,
      `${endpoint}-connect`,
      challenge,
      `${sessionId.replaceAll("-", "")}|${role}|${fingerprint}`,
    );
    return `${apiPrefix}/sessions/${sessionId}/${endpoint}?role=${role}&fingerprint=${fingerprint}` +
      `&challengeId=${challenge.id}&signature=${encodeURIComponent(signature)}`;
  }

  const hostSocket = await openLocalWebSocket(await socketUrl("host", host.identity), token);
  try {
    const controllerSocket = await openLocalWebSocket(
      await socketUrl("controller", controller.identity),
      token,
    );
    return { hostSocket, controllerSocket };
  } catch (error) {
    hostSocket.close();
    throw error;
  }
}

async function expectDataRelayRejected({
  hostSocket,
  controllerSocket,
  fromHost = false,
  payload,
  label,
}) {
  const sender = fromHost ? hostSocket : controllerSocket;
  sender.sendFrame(0x1, payload);
  await expectSocketClosed(controllerSocket, 3000, `${label} Controller data endpoint`);
  await expectSocketClosed(hostSocket, 3000, `${label} Host data endpoint`);
}

async function exerciseEligibleTerminalRelay({
  session,
  host,
  controller,
  token,
  label,
}) {
  const terminalId = crypto.randomUUID();
  let hostData = null;
  let controllerData = null;
  let hostScreen = null;
  let controllerScreen = null;

  async function expectRelay(sender, receiver, payload, description) {
    sender.sendFrame(0x1, payload);
    const frame = await receiver.receiveFrame();
    if (frame.opcode !== 0x1 || !frame.payload.equals(payload)) {
      throw new Error(`${label}: ${description} was not relayed.`);
    }
  }

  try {
    ({ hostSocket: hostData, controllerSocket: controllerData } = await openSessionPair({
      sessionId: session.id,
      endpoint: "data",
      host,
      controller,
      token,
    }));

    // Terminal traffic is only relayed while the paired screen room exists
    // and full control is enabled; non-terminal data is unaffected.
    controllerData.sendFrame(0x1, terminalStartPayload(terminalId));
    await expectNoFrame(hostData, 400, `${label} terminal start without a screen room`);
    const ping = Buffer.from(JSON.stringify({ type: "data-ping" }));
    controllerData.sendFrame(0x1, ping);
    const relayedPing = await hostData.receiveFrame();
    if (relayedPing.opcode !== 0x1 || !relayedPing.payload.equals(ping)) {
      throw new Error(`${label}: non-terminal data was not relayed without a screen room.`);
    }

    ({ hostSocket: hostScreen, controllerSocket: controllerScreen } = await openSessionPair({
      sessionId: session.id,
      endpoint: "screen",
      host,
      controller,
      token,
    }));
    await expectControlState(hostScreen, true, `${label} Host initial control`);
    await expectControlState(controllerScreen, true, `${label} Controller initial control`);

    // Once full control is active, the same data pair carries every valid
    // Controller-to-Host and Host-to-Controller terminal message, including
    // boundary sizes for columns, rows, input bytes, output bytes, and text.
    await expectRelay(
      controllerData,
      hostData,
      terminalStartPayload(terminalId, "powershell", 20, 5),
      "terminal-start at minimum bounds",
    );
    const secondTerminalId = crypto.randomUUID();
    await expectRelay(
      controllerData,
      hostData,
      terminalStartPayload(secondTerminalId, "cmd", 500, 200),
      "terminal-start at maximum bounds",
    );
    await expectRelay(
      controllerData,
      hostData,
      terminalPayload("terminal-input", terminalId, {
        data: Buffer.alloc(8192, 0x41).toString("base64"),
      }),
      "terminal-input at maximum raw byte length",
    );
    await expectRelay(
      controllerData,
      hostData,
      terminalPayload("terminal-close", secondTerminalId),
      "terminal-close",
    );
    await expectRelay(
      hostData,
      controllerData,
      terminalPayload("terminal-output", terminalId, {
        stream: "stdout",
        data: Buffer.alloc(32768, 0x42).toString("base64"),
      }),
      "terminal-output stdout at maximum raw byte length",
    );
    await expectRelay(
      hostData,
      controllerData,
      terminalPayload("terminal-output", terminalId, {
        stream: "stderr",
        data: Buffer.from("warning: UTF-8 \u2713\n").toString("base64"),
      }),
      "terminal-output stderr",
    );
    await expectRelay(
      hostData,
      controllerData,
      terminalPayload("terminal-exit", terminalId, { code: 0, message: null }),
      "terminal-exit with a null message",
    );
    await expectRelay(
      hostData,
      controllerData,
      terminalPayload("terminal-exit", secondTerminalId, {
        code: -1,
        message: "x".repeat(400),
      }),
      "terminal-exit with a maximum-length message",
    );
    await expectRelay(
      hostData,
      controllerData,
      terminalPayload("terminal-error", secondTerminalId, {
        message: "e".repeat(400),
      }),
      "terminal-error with a maximum-length message",
    );

    // Turning off full control drops terminal messages in both directions
    // without closing the data channel; turning control back on resumes them.
    hostScreen.sendFrame(0x1, Buffer.from(JSON.stringify({ type: "control", enabled: false })));
    await expectControlState(hostScreen, false, `${label} Host control revocation`);
    await expectControlState(controllerScreen, false, `${label} Controller control revocation`);
    controllerData.sendFrame(0x1, terminalPayload("terminal-input", terminalId, {
      data: Buffer.from("whoami\r\n").toString("base64"),
    }));
    await expectNoFrame(hostData, 400, `${label} Controller terminal input while control is off`);
    hostData.sendFrame(0x1, terminalPayload("terminal-output", terminalId, {
      stream: "stdout",
      data: Buffer.from("blocked\r\n").toString("base64"),
    }));
    await expectNoFrame(controllerData, 400, `${label} Host terminal output while control is off`);
    const alivePing = Buffer.from(JSON.stringify({ type: "data-ping" }));
    hostData.sendFrame(0x1, alivePing);
    const relayedAlivePing = await controllerData.receiveFrame();
    if (relayedAlivePing.opcode !== 0x1 || !relayedAlivePing.payload.equals(alivePing)) {
      throw new Error(`${label}: non-terminal data was not relayed while control was off.`);
    }
    hostScreen.sendFrame(0x1, Buffer.from(JSON.stringify({ type: "control", enabled: true })));
    await expectControlState(hostScreen, true, `${label} Host control re-enable`);
    await expectControlState(controllerScreen, true, `${label} Controller control re-enable`);
    await expectRelay(
      controllerData,
      hostData,
      terminalPayload("terminal-input", terminalId, {
        data: Buffer.from("dir\r\n").toString("base64"),
      }),
      "terminal-input after control was re-enabled",
    );

    controllerData.close();
    hostData.close();
    controllerData = null;
    hostData = null;
    await delay(150);

    const rejectionCases = [
      {
        label: "terminal-start invalid shell",
        payload: terminalStartPayload(crypto.randomUUID(), "bash"),
      },
      {
        label: "terminal-start columns below minimum",
        payload: terminalStartPayload(crypto.randomUUID(), "powershell", 19, 40),
      },
      {
        label: "terminal-start rows above maximum",
        payload: terminalStartPayload(crypto.randomUUID(), "cmd", 80, 201),
      },
      {
        label: "terminal-close invalid terminal id",
        payload: terminalPayload("terminal-close", "not-a-guid"),
      },
      {
        label: "Host terminal-start wrong direction",
        fromHost: true,
        payload: terminalStartPayload(crypto.randomUUID()),
      },
      {
        label: "Controller terminal-output wrong direction",
        payload: terminalPayload("terminal-output", crypto.randomUUID(), {
          stream: "stdout",
          data: Buffer.from("nope").toString("base64"),
        }),
      },
      {
        label: "terminal-input unpadded base64",
        payload: terminalPayload("terminal-input", crypto.randomUUID(), { data: "YQ" }),
      },
      {
        label: "terminal-input misplaced base64 padding",
        payload: terminalPayload("terminal-input", crypto.randomUUID(), { data: "YQ==YQ==" }),
      },
      {
        label: "terminal-input non-zero base64 padding bits",
        payload: terminalPayload("terminal-input", crypto.randomUUID(), { data: "AB==" }),
      },
      {
        label: "terminal-input oversized raw payload",
        payload: terminalPayload("terminal-input", crypto.randomUUID(), {
          data: Buffer.alloc(8193, 0x41).toString("base64"),
        }),
      },
      {
        label: "terminal-output invalid stream",
        fromHost: true,
        payload: terminalPayload("terminal-output", crypto.randomUUID(), {
          stream: "console",
          data: Buffer.from("nope").toString("base64"),
        }),
      },
      {
        label: "terminal-output oversized raw payload",
        fromHost: true,
        payload: terminalPayload("terminal-output", crypto.randomUUID(), {
          stream: "stdout",
          data: Buffer.alloc(32769, 0x42).toString("base64"),
        }),
      },
      {
        label: "terminal-exit non-integer code",
        fromHost: true,
        payload: terminalPayload("terminal-exit", crypto.randomUUID(), {
          code: 1.5,
          message: null,
        }),
      },
      {
        label: "terminal-exit oversized message",
        fromHost: true,
        payload: terminalPayload("terminal-exit", crypto.randomUUID(), {
          code: 0,
          message: "x".repeat(401),
        }),
      },
      {
        label: "terminal-error blank message",
        fromHost: true,
        payload: terminalPayload("terminal-error", crypto.randomUUID(), { message: "   " }),
      },
      {
        label: "terminal-error oversized message",
        fromHost: true,
        payload: terminalPayload("terminal-error", crypto.randomUUID(), {
          message: "e".repeat(401),
        }),
      },
      {
        label: "terminal-error excessive JSON depth",
        fromHost: true,
        payload: Buffer.from(JSON.stringify({
          type: "terminal-error",
          terminalId: crypto.randomUUID(),
          message: "valid",
          extra: {
            level1: {
              level2: {
                level3: {
                  level4: {
                    level5: {
                      level6: {
                        level7: { level8: "deep" },
                      },
                    },
                  },
                },
              },
            },
          },
        })),
      },
      {
        label: "terminal text over size limit",
        fromHost: true,
        payload: Buffer.from(JSON.stringify({
          type: "terminal-output",
          terminalId: crypto.randomUUID(),
          stream: "stdout",
          data: Buffer.alloc(32768, 0x43).toString("base64"),
          pad: "p".repeat(8000),
        })),
      },
      {
        label: "unlisted terminal message type",
        payload: Buffer.from(JSON.stringify({
          type: "terminal-resize",
          terminalId: crypto.randomUUID(),
          cols: 80,
          rows: 24,
        })),
      },
    ];

    for (const rejection of rejectionCases) {
      const pair = await openSessionPair({
        sessionId: session.id,
        endpoint: "data",
        host,
        controller,
        token,
      });
      try {
        await expectDataRelayRejected({
          hostSocket: pair.hostSocket,
          controllerSocket: pair.controllerSocket,
          fromHost: rejection.fromHost === true,
          payload: rejection.payload,
          label: `${label} ${rejection.label}`,
        });
      } finally {
        pair.controllerSocket.close();
        pair.hostSocket.close();
      }
      await delay(150);
    }
  } finally {
    controllerData?.close();
    hostData?.close();
    controllerScreen?.close();
    hostScreen?.close();
  }
}

async function exerciseP0Relay(hostSocket, controllerSocket, label) {
  async function expectRelay(sender, receiver, message, direction) {
    const payload = Buffer.from(JSON.stringify(message));
    sender.sendFrame(0x1, payload);
    const frame = await receiver.receiveFrame();
    if (frame.opcode !== 0x1 || !frame.payload.equals(payload)) {
      throw new Error(`${label}: ${message.type} was not relayed ${direction}.`);
    }
  }

  await expectRelay(controllerSocket, hostSocket, {
    type: "screen-protocol",
    version: 2,
  }, "to the Host");

  await expectRelay(controllerSocket, hostSocket, {
    type: "stream-feedback",
    rttMs: 12,
    recvFps: 29.5,
    queue: 1,
    dropped: 0,
    frameAgeMs: 20,
    requestKeyframe: false,
  }, "to the Host");

  const probe = {
    type: "latency-probe",
    id: 7,
    t0: Date.now(),
  };
  await expectRelay(controllerSocket, hostSocket, probe, "to the Host");
  await expectRelay(hostSocket, controllerSocket, probe, "back to the Controller");

  const restartRequestId = crypto.randomUUID();
  await expectRelay(controllerSocket, hostSocket, {
    type: "power-request",
    requestId: restartRequestId,
    action: "restart",
  }, "to the Host");
  await expectRelay(hostSocket, controllerSocket, {
    type: "power-result",
    requestId: restartRequestId,
    action: "restart",
    ok: true,
    message: "Restart started. The PC is restarting now.",
  }, "back to the Controller");

  const shutdownRequestId = crypto.randomUUID();
  await expectRelay(controllerSocket, hostSocket, {
    type: "power-request",
    requestId: shutdownRequestId,
    action: "shutdown",
  }, "to the Host");
  await expectRelay(hostSocket, controllerSocket, {
    type: "power-result",
    requestId: shutdownRequestId,
    action: "shutdown",
    ok: false,
    message: "Full control is not active for this session.",
  }, "back to the Controller");

  await expectRelay(hostSocket, controllerSocket, {
    type: "screen-protocol",
    version: 2,
    codec: "h264",
    width: 1280,
    height: 720,
    fps: 30,
    bitrate: 2000000,
  }, "to the Controller");

  const burstTotal = 320;
  for (let index = 0; index < burstTotal; index++) {
    controllerSocket.sendFrame(0x1, Buffer.from(JSON.stringify({
      type: "input",
      kind: "mouse-move",
      x: (index % 100) / 100,
      y: 0.5,
    })));
  }
  const marker = Buffer.from(JSON.stringify({
    type: "input",
    kind: "key",
    vk: 66,
    down: true,
    extended: false,
  }));
  controllerSocket.sendFrame(0x1, marker);
  let forwardedMoves = 0;
  let markerSeen = false;
  for (let received = 0; received <= burstTotal; received++) {
    const frame = await hostSocket.receiveFrame();
    if (frame.opcode !== 0x1) {
      throw new Error(`${label}: the input burst produced a non-text frame.`);
    }
    if (frame.payload.equals(marker)) {
      markerSeen = true;
      break;
    }
    let message;
    try {
      message = JSON.parse(frame.payload.toString("utf8"));
    } catch {
      throw new Error(`${label}: the input burst produced invalid JSON.`);
    }
    if (message.type !== "input" || message.kind !== "mouse-move") {
      throw new Error(`${label}: unexpected frame during the input burst: ${message.type}.`);
    }
    forwardedMoves++;
  }
  if (!markerSeen) {
    throw new Error(`${label}: the key input after the mouse burst was not relayed.`);
  }
  if (forwardedMoves < 140 || forwardedMoves >= burstTotal) {
    throw new Error(
      `${label}: the mouse burst forwarded ${forwardedMoves} of ${burstTotal} moves instead of dropping excess moves.`,
    );
  }

  await expectRelay(controllerSocket, hostSocket, {
    type: "latency-probe",
    id: 8,
    t0: Date.now(),
  }, "after the input burst");
}

async function enrollDevice(name, token, apiPrefix = "/api") {
  const identity = createDeviceIdentity();
  const challenge = await request(`${apiPrefix}/challenges`, "POST", undefined, token);
  const enrollment = {
    name,
    fingerprint: identity.fingerprint,
    publicKey: identity.publicKey.toString("base64"),
    challengeId: challenge.id,
    signature: signProof(identity, "device-enroll", challenge, identity.fingerprint),
  };
  const device = await request(`${apiPrefix}/devices`, "POST", enrollment, token);
  await request(`${apiPrefix}/devices`, "POST", enrollment, token, 401);
  return { identity, device };
}

async function exerciseDirectEndpoint({
  session,
  host,
  controller,
  token,
  apiPrefix = "/api",
  label,
}) {
  const hostFingerprint = host.identity.fingerprint;
  const controllerFingerprint = controller.identity.fingerprint;
  const sessionId = session.id;
  const compactSessionId = sessionId.replaceAll("-", "");
  const endpointPath = `${apiPrefix}/sessions/${sessionId}/direct-endpoint`;
  const statusPath = `${endpointPath}/status`;
  const statusBefore = await request(
    `${statusPath}?fingerprint=${controllerFingerprint}`,
    "GET",
    undefined,
    token,
  );
  if (statusBefore.available !== false) {
    throw new Error(`${label}: an unregistered direct endpoint was reported as available.`);
  }
  await request(
    `${statusPath}?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    token,
    401,
  );

  // Structural validation happens before proof consumption.
  await request(`${endpointPath}?fingerprint=${hostFingerprint}`, "POST", {
    candidates: [],
    certificateFingerprint: "0".repeat(64),
    key: "A".repeat(43),
    challengeId: crypto.randomUUID(),
    signature: Buffer.alloc(64).toString("base64"),
  }, token, 400);
  await request(`${endpointPath}?fingerprint=${hostFingerprint}`, "POST", {
    candidates: [{ host: "not-an-ip", port: 45678 }],
    certificateFingerprint: "0".repeat(64),
    key: "A".repeat(43),
    challengeId: crypto.randomUUID(),
    signature: Buffer.alloc(64).toString("base64"),
  }, token, 400);

  // Only the session's Host device may register, and only after a valid proof.
  await request(`${endpointPath}?fingerprint=${controllerFingerprint}`, "POST", {
    candidates: [{ host: "192.168.1.20", port: 45678 }],
    certificateFingerprint: "0".repeat(64),
    key: "A".repeat(43),
    challengeId: crypto.randomUUID(),
    signature: Buffer.alloc(64).toString("base64"),
  }, token, 401);

  const candidates = [
    { host: "192.168.1.20", port: 45678 },
    { host: "100.64.1.20", port: 45678 },
  ];
  const certificateFingerprint = crypto.randomBytes(32).toString("hex");
  const key = crypto.randomBytes(32).toString("base64url");
  const registerChallenge = await request(`${apiPrefix}/challenges`, "POST", undefined, token);
  const registerResource = `${compactSessionId}|host|${hostFingerprint}`;
  await request(`${endpointPath}?fingerprint=${hostFingerprint}`, "POST", {
    candidates,
    certificateFingerprint,
    key,
    challengeId: registerChallenge.id,
    signature: signProof(
      host.identity,
      "direct-register",
      registerChallenge,
      registerResource,
    ),
  }, token, 204);

  // A lookup with an invalid Controller proof must be rejected.
  const badLookupChallenge = await request(`${apiPrefix}/challenges`, "POST", undefined, token);
  const lookupResource = `${compactSessionId}|controller|${controllerFingerprint}`;
  await request(
    `${endpointPath}?role=controller&fingerprint=${controllerFingerprint}` +
      `&challengeId=${badLookupChallenge.id}` +
      `&signature=${encodeURIComponent(signProof(
        controller.identity,
        "direct-lookup",
        badLookupChallenge,
        `${lookupResource}|wrong`,
      ))}`,
    "GET",
    undefined,
    token,
    401,
  );

  const lookupChallenge = await request(`${apiPrefix}/challenges`, "POST", undefined, token);
  const endpoint = await request(
    `${endpointPath}?role=controller&fingerprint=${controllerFingerprint}` +
      `&challengeId=${lookupChallenge.id}` +
      `&signature=${encodeURIComponent(signProof(
        controller.identity,
        "direct-lookup",
        lookupChallenge,
        lookupResource,
      ))}`,
    "GET",
    undefined,
    token,
  );
  if (endpoint.certificateFingerprint !== certificateFingerprint || endpoint.key !== key ||
      JSON.stringify(endpoint.candidates) !== JSON.stringify(candidates)) {
    throw new Error(`${label}: the Controller did not receive the registered direct endpoint.`);
  }
  const statusAfter = await request(
    `${statusPath}?fingerprint=${controllerFingerprint}`,
    "GET",
    undefined,
    token,
  );
  if (statusAfter.available !== true) {
    throw new Error(`${label}: a registered direct endpoint was not reported as available.`);
  }
}

async function exerciseClearedDirectEndpoint({
  session,
  controller,
  token,
  apiPrefix = "/api",
}) {
  const compactSessionId = session.id.replaceAll("-", "");
  const controllerFingerprint = controller.identity.fingerprint;
  // The session is approved when the endpoint is active; after the session
  // ended neither the status nor the signed lookup may expose the endpoint.
  await request(
    `${apiPrefix}/sessions/${session.id}/direct-endpoint/status?fingerprint=${controllerFingerprint}`,
    "GET",
    undefined,
    token,
    404,
  );
  const challenge = await request(`${apiPrefix}/challenges`, "POST", undefined, token);
  const resource = `${compactSessionId}|controller|${controllerFingerprint}`;
  await request(
    `${apiPrefix}/sessions/${session.id}/direct-endpoint` +
      `?role=controller&fingerprint=${controllerFingerprint}` +
      `&challengeId=${challenge.id}` +
      `&signature=${encodeURIComponent(signProof(
        controller.identity,
        "direct-lookup",
        challenge,
        resource,
      ))}`,
    "GET",
    undefined,
    token,
    404,
  );
}

async function run() {
  await request("/health");
  const googleConfig = await request("/auth/google/config");
  if (typeof googleConfig.enabled !== "boolean") {
    throw new Error("Google sign-in configuration status was not returned.");
  }
  if (!googleConfig.enabled) {
    await request("/auth/google/exchange", "POST", {
      code: "not-a-real-code",
      codeVerifier: "A".repeat(43),
      redirectUri: "http://127.0.0.1:49152/",
    }, undefined, 503);
  }
  const email = `nexa-${crypto.randomBytes(8).toString("hex")}@local.invalid`;
  const password = `Nexa!${crypto.randomBytes(16).toString("hex")}Aa1`;
  await request("/auth/register", "POST", { email, password });
  const login = await request("/auth/login?useCookies=false", "POST", { email, password });
  if (!login.accessToken) throw new Error("Login did not return an access token.");
  if (!login.refreshToken) throw new Error("Login did not return a refresh token.");
  const refreshedLogin = await request("/auth/refresh", "POST", { refreshToken: login.refreshToken });
  if (!refreshedLogin.accessToken || !refreshedLogin.refreshToken) {
    throw new Error("Token refresh did not return a new access and refresh token.");
  }
  const refreshedAccountInfo = await request(
    "/auth/manage/info",
    "GET",
    undefined,
    refreshedLogin.accessToken);
  if (refreshedAccountInfo.email !== email) {
    throw new Error("Refreshed session returned the wrong account.");
  }
  login.accessToken = refreshedLogin.accessToken;

  const host = await enrollDevice("Smoke Test Host", login.accessToken);
  const controller = await enrollDevice("Smoke Test Controller", login.accessToken);
  const devices = await request("/api/devices", "GET", undefined, login.accessToken);
  if (devices.length !== 2) throw new Error("Expected the two enrolled devices.");

  const hostId = host.device.id;
  const hostFingerprint = host.device.fingerprint;
  const controllerFingerprint = controller.device.fingerprint;

  // Presence: the device list poll carries the caller fingerprint so a signed-in
  // device stays online, and creating a session marks both participants online.
  const enrolledAt = Date.parse(host.device.lastSeenAt);
  await new Promise((resolve) => setTimeout(resolve, 6000));
  const afterHeartbeat = await request(
    `/api/devices?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  const hostRow = afterHeartbeat.find((entry) => entry.id === hostId);
  const controllerRowAfterHeartbeat = afterHeartbeat.find((entry) => entry.id === controller.device.id);
  if (!hostRow || Date.parse(hostRow.lastSeenAt) <= enrolledAt + 5000) {
    throw new Error("Device list polling did not refresh the polling device heartbeat.");
  }
  if (!controllerRowAfterHeartbeat ||
      Date.parse(controllerRowAfterHeartbeat.lastSeenAt) > enrolledAt + 2000) {
    throw new Error("The polling device heartbeat updated an unrelated device.");
  }

  const viewOnlyChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const viewOnlyResource = `${hostId.replaceAll("-", "")}|${controllerFingerprint}`;
  const viewOnlySession = await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    challengeId: viewOnlyChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      viewOnlyChallenge,
      viewOnlyResource,
    ),
  }, login.accessToken, 202);
  if (viewOnlySession.status !== "Approved") {
    throw new Error("A same-account view-only session was not approved automatically.");
  }
  const afterSession = await request("/api/devices", "GET", undefined, login.accessToken);
  const sessionHostRow = afterSession.find((entry) => entry.id === hostId);
  const sessionControllerRow = afterSession.find((entry) => entry.id === controller.device.id);
  if (!sessionHostRow || !sessionControllerRow ||
      Date.parse(sessionHostRow.lastSeenAt) <= enrolledAt + 5000 ||
      Date.parse(sessionControllerRow.lastSeenAt) <= enrolledAt + 5000) {
    throw new Error("Creating a session did not refresh the presence of both participants.");
  }
  const pendingSessions = await request(
    `/api/sessions/pending?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (pendingSessions.length !== 0) {
    throw new Error("A same-account session was left pending for Host approval.");
  }
  const trustedActiveSessions = await request(
    `/api/sessions/trusted-active?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  const viewOnlyEntry = trustedActiveSessions.find((entry) => entry.id === viewOnlySession.id);
  if (!viewOnlyEntry) {
    throw new Error("The Host could not discover the auto-approved same-account session.");
  }
  if (viewOnlyEntry.fullAccess !== false) {
    throw new Error("A view-only session was marked for automatic full control.");
  }
  const activeAccountSessions = await request(
    `/api/sessions/active?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (activeAccountSessions.some((entry) => entry.id === viewOnlySession.id)) {
    throw new Error("A same-account session leaked into the Remote Support active list.");
  }
  const viewOnlyRateWindowStartedAt = Date.now();
  {
    // A view-only session shares the data channel for file transfer but is
    // never eligible for Terminal; a terminal message ends the data relay.
    const pair = await openSessionPair({
      sessionId: viewOnlySession.id,
      endpoint: "data",
      host,
      controller,
      token: login.accessToken,
    });
    try {
      await expectDataRelayRejected({
        hostSocket: pair.hostSocket,
        controllerSocket: pair.controllerSocket,
        payload: terminalStartPayload(crypto.randomUUID()),
        label: "View-only session",
      });
    } finally {
      pair.controllerSocket.close();
      pair.hostSocket.close();
    }
  }
  const viewOnlyEndChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const viewOnlyEndResource =
    `${viewOnlySession.id.replaceAll("-", "")}|controller|${controllerFingerprint}`;
  await request(
    `/api/sessions/${viewOnlySession.id}/end?fingerprint=${controllerFingerprint}`,
    "POST",
    {
      role: "controller",
      challengeId: viewOnlyEndChallenge.id,
      signature: signProof(
        controller.identity,
        "session-end",
        viewOnlyEndChallenge,
        viewOnlyEndResource,
      ),
    },
    login.accessToken,
  );

  const fullAccessBadChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    fullAccess: true,
    challengeId: fullAccessBadChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      fullAccessBadChallenge,
      viewOnlyResource,
    ),
  }, login.accessToken, 401);

  const fullAccessChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const fullAccessRequest = await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    fullAccess: true,
    challengeId: fullAccessChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      fullAccessChallenge,
      `${viewOnlyResource}|full:1`,
    ),
  }, login.accessToken, 202);
  if (fullAccessRequest.status !== "Approved") {
    throw new Error("A same-account full-control session was not approved automatically.");
  }
  const fullAccessActive = await request(
    `/api/sessions/trusted-active?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  const fullAccessEntry = fullAccessActive.find((entry) => entry.id === fullAccessRequest.id);
  if (!fullAccessEntry) {
    throw new Error("The Host could not discover the same-account full-control session.");
  }
  if (fullAccessEntry.fullAccess !== true) {
    throw new Error("The Host did not receive the automatic full-control state.");
  }
  // Same-account direct access: reconnecting from the same Controller replaces
  // its previous Approved session instead of returning 409, so one-click
  // connect keeps working after a retry or app restart.
  const reconnectChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const reconnectRequest = await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    challengeId: reconnectChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      reconnectChallenge,
      viewOnlyResource,
    ),
  }, login.accessToken, 202);
  if (reconnectRequest.status !== "Approved" || reconnectRequest.id === fullAccessRequest.id) {
    throw new Error("A same-controller reconnect did not create a fresh Approved session.");
  }
  const replacedSession = await request(
    `/api/sessions/${fullAccessRequest.id}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (replacedSession.status !== "Ended") {
    throw new Error("The previous same-controller session was not ended on reconnect.");
  }
  const reconnectedActive = await request(
    `/api/sessions/trusted-active?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (reconnectedActive.some((entry) => entry.id === fullAccessRequest.id)) {
    throw new Error("The replaced session was still offered to the Host.");
  }
  const reconnectedEntry = reconnectedActive.find((entry) => entry.id === reconnectRequest.id);
  if (!reconnectedEntry || reconnectedEntry.fullAccess !== false) {
    throw new Error("The reconnected view-only session was not offered to the Host.");
  }

  // A different Controller still cannot interrupt an active same-account session.
  const otherController = await enrollDevice("Smoke Test Other Controller", login.accessToken);
  const otherFingerprint = otherController.device.fingerprint;
  const otherChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint: otherFingerprint,
    challengeId: otherChallenge.id,
    signature: signProof(
      otherController.identity,
      "session-request",
      otherChallenge,
      `${hostId.replaceAll("-", "")}|${otherFingerprint}`,
    ),
  }, login.accessToken, 409);

  const reconnectEndChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const reconnectEndResource =
    `${reconnectRequest.id.replaceAll("-", "")}|controller|${controllerFingerprint}`;
  await request(
    `/api/sessions/${reconnectRequest.id}/end?fingerprint=${controllerFingerprint}`,
    "POST",
    {
      role: "controller",
      challengeId: reconnectEndChallenge.id,
      signature: signProof(
        controller.identity,
        "session-end",
        reconnectEndChallenge,
        reconnectEndResource,
      ),
    },
    login.accessToken,
  );

  // Self-session reconnect (this PC reconnecting to itself) follows the same
  // replace-on-reconnect rule instead of getting stuck behind its old session.
  async function requestSelfSession() {
    const challenge = await request("/api/challenges", "POST", undefined, login.accessToken);
    return request("/api/sessions", "POST", {
      hostDeviceId: hostId,
      controllerFingerprint: hostFingerprint,
      selfSession: true,
      challengeId: challenge.id,
      signature: signProof(
        host.identity,
        "session-request",
        challenge,
        `${hostId.replaceAll("-", "")}|${hostFingerprint}`,
      ),
    }, login.accessToken, 202);
  }
  const firstSelfSession = await requestSelfSession();
  if (firstSelfSession.status !== "Approved") {
    throw new Error("A self-session was not approved automatically.");
  }
  const secondSelfSession = await requestSelfSession();
  if (secondSelfSession.status !== "Approved" || secondSelfSession.id === firstSelfSession.id) {
    throw new Error("A same-PC reconnect did not create a fresh Approved self-session.");
  }
  const replacedSelfSession = await request(
    `/api/sessions/${firstSelfSession.id}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (replacedSelfSession.status !== "Ended") {
    throw new Error("The previous self-session was not ended on reconnect.");
  }
  {
    // Self-sessions connect a PC to itself and must never expose a Terminal.
    const pair = await openSessionPair({
      sessionId: secondSelfSession.id,
      endpoint: "data",
      host,
      controller: host,
      token: login.accessToken,
    });
    try {
      await expectDataRelayRejected({
        hostSocket: pair.hostSocket,
        controllerSocket: pair.controllerSocket,
        payload: terminalStartPayload(crypto.randomUUID()),
        label: "Self-session",
      });
    } finally {
      pair.controllerSocket.close();
      pair.hostSocket.close();
    }
  }
  const selfEndChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  await request(
    `/api/sessions/${secondSelfSession.id}/end?fingerprint=${hostFingerprint}`,
    "POST",
    {
      role: "controller",
      challengeId: selfEndChallenge.id,
      signature: signProof(
        host.identity,
        "session-end",
        selfEndChallenge,
        `${secondSelfSession.id.replaceAll("-", "")}|controller|${hostFingerprint}`,
      ),
    },
    login.accessToken,
  );

  // Transfer-only sessions let File Transfer start from the dashboard without
  // opening a view session first: they are auto-approved, never grant control,
  // are discoverable by the Host, reject screen sockets, and carry /data.
  const transferFullAccessChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    fullAccess: true,
    transferOnly: true,
    challengeId: transferFullAccessChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      transferFullAccessChallenge,
      `${viewOnlyResource}|full:1`,
    ),
  }, login.accessToken, 400);

  const transferBadSignatureChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    transferOnly: true,
    challengeId: transferBadSignatureChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      transferBadSignatureChallenge,
      viewOnlyResource,
    ),
  }, login.accessToken, 401);

  const transferChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const transferSession = await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    transferOnly: true,
    challengeId: transferChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      transferChallenge,
      `${viewOnlyResource}|transfer:1`,
    ),
  }, login.accessToken, 202);
  if (transferSession.status !== "Approved" || transferSession.transferOnly !== true) {
    throw new Error("A transfer-only session was not auto-approved as transfer-only.");
  }
  const fetchedTransferSession = await request(
    `/api/sessions/${transferSession.id}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (fetchedTransferSession.transferOnly !== true) {
    throw new Error("The transfer-only flag was not returned by session status.");
  }
  const transferTrustedActive = await request(
    `/api/sessions/trusted-active?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  const transferEntry = transferTrustedActive.find((entry) => entry.id === transferSession.id);
  if (!transferEntry) {
    throw new Error("The Host could not discover the transfer-only session.");
  }
  if (transferEntry.fullAccess !== false || transferEntry.transferOnly !== true) {
    throw new Error("The transfer-only session was offered with control or without its transfer flag.");
  }
  const transferScreenActive = await request(
    `/api/sessions/active?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (transferScreenActive.some((entry) => entry.id === transferSession.id || entry.transferOnly)) {
    throw new Error("The transfer-only session appeared in the screen-sharing active list.");
  }

  const transferSocketUrl = async (endpoint, role, identity, purpose) => {
    const challenge = await request("/api/challenges", "POST", undefined, login.accessToken);
    const fingerprint = identity.fingerprint;
    const signature = signProof(
      identity,
      purpose,
      challenge,
      `${transferSession.id.replaceAll("-", "")}|${role}|${fingerprint}`,
    );
    return `/api/sessions/${transferSession.id}/${endpoint}?role=${role}&fingerprint=${fingerprint}` +
      `&challengeId=${challenge.id}&signature=${encodeURIComponent(signature)}`;
  };
  let transferScreenRejected = false;
  try {
    const rejectedScreen = await openLocalWebSocket(
      await transferSocketUrl("screen", "host", host.identity, "screen-connect"),
      login.accessToken,
    );
    rejectedScreen.close();
  } catch (error) {
    transferScreenRejected = String(error?.message ?? error).includes("400");
  }
  if (!transferScreenRejected) {
    throw new Error("A transfer-only session accepted a screen socket.");
  }

  let transferHostSocket;
  let transferControllerSocket;
  try {
    transferHostSocket = await openLocalWebSocket(
      await transferSocketUrl("data", "host", host.identity, "data-connect"),
      login.accessToken,
    );
    transferControllerSocket = await openLocalWebSocket(
      await transferSocketUrl("data", "controller", controller.identity, "data-connect"),
      login.accessToken,
    );
    await exerciseDataChannel(transferHostSocket, transferControllerSocket, "Transfer-only session");
    await expectDataRelayRejected({
      hostSocket: transferHostSocket,
      controllerSocket: transferControllerSocket,
      payload: terminalStartPayload(crypto.randomUUID()),
      label: "Transfer-only session",
    });
  } finally {
    transferControllerSocket?.close();
    transferHostSocket?.close();
  }
  const transferEndChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  await request(
    `/api/sessions/${transferSession.id}/end?fingerprint=${controllerFingerprint}`,
    "POST",
    {
      role: "controller",
      challengeId: transferEndChallenge.id,
      signature: signProof(
        controller.identity,
        "session-end",
        transferEndChallenge,
        `${transferSession.id.replaceAll("-", "")}|controller|${controllerFingerprint}`,
      ),
    },
    login.accessToken,
  );
  const endedTransferSession = await request(
    `/api/sessions/${transferSession.id}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (endedTransferSession.status !== "Ended") {
    throw new Error("The transfer-only session did not end.");
  }
  console.log("PASS transfer-only session flow");

  const supportChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const supportResource =
    `${hostId.replaceAll("-", "")}|true|AfterEverySessionEnds`;
  const supportSettings = await request(
    `/api/devices/${hostId}/support?fingerprint=${hostFingerprint}`,
    "POST",
    {
      enabled: true,
      refreshPolicy: "AfterEverySessionEnds",
      challengeId: supportChallenge.id,
      signature: signProof(host.identity, "support-settings", supportChallenge, supportResource),
    },
    login.accessToken,
  );
  if (!supportSettings.enabled || !supportSettings.verificationCode) {
    throw new Error("Enabling Remote Support did not return a temporary code.");
  }
  if (supportSettings.supportId !== host.device.supportId) {
    throw new Error("The Host support ID did not match the enrolled device.");
  }

  async function requestSupportSession(code, expectedStatus) {
    const normalizedCode = code.trim().toUpperCase();
    const challenge = await request("/api/challenges", "POST", undefined, login.accessToken);
    const resource = `${host.device.supportId}|${controllerFingerprint}|${normalizedCode}`;
    return request("/api/sessions/support", "POST", {
      hostSupportId: host.device.supportId,
      controllerFingerprint,
      verificationCode: normalizedCode,
      challengeId: challenge.id,
      signature: signProof(
        controller.identity,
        "support-session-request",
        challenge,
        resource,
      ),
    }, login.accessToken, expectedStatus);
  }

  const wrongCode = supportSettings.verificationCode[0] === "2"
    ? `3${supportSettings.verificationCode.slice(1)}`
    : `2${supportSettings.verificationCode.slice(1)}`;
  await requestSupportSession(wrongCode, 401);
  const session = await requestSupportSession(supportSettings.verificationCode, 202);
  if (session.status !== "Approved") {
    throw new Error("The valid temporary code did not authorize the support session.");
  }
  const accountSupportActive = await request(
    `/api/sessions/active?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  const accountSupportEntry = accountSupportActive.find((entry) => entry.id === session.id);
  if (!accountSupportEntry) {
    throw new Error("The Host did not discover the same-account support session.");
  }
  if (accountSupportEntry.fullAccess !== true) {
    throw new Error("A same-account support session was not marked for automatic full control.");
  }

  const screenUrl = async (role, identity) => {
    const challenge = await request("/api/challenges", "POST", undefined, login.accessToken);
    const fingerprint = identity.fingerprint;
    const signature = signProof(
      identity,
      "screen-connect",
      challenge,
      `${session.id.replaceAll("-", "")}|${role}|${fingerprint}`,
    );
    return `/api/sessions/${session.id}/screen?role=${role}&fingerprint=${fingerprint}` +
      `&challengeId=${challenge.id}&signature=${encodeURIComponent(signature)}`;
  };
  const dataUrl = async (role, identity) => {
    const challenge = await request("/api/challenges", "POST", undefined, login.accessToken);
    const fingerprint = identity.fingerprint;
    const signature = signProof(
      identity,
      "data-connect",
      challenge,
      `${session.id.replaceAll("-", "")}|${role}|${fingerprint}`,
    );
    return `/api/sessions/${session.id}/data?role=${role}&fingerprint=${fingerprint}` +
      `&challengeId=${challenge.id}&signature=${encodeURIComponent(signature)}`;
  };

  let hostSocket;
  let controllerSocket;
  let dataHostSocket;
  let dataControllerSocket;
  await exerciseDirectEndpoint({
    session,
    host,
    controller,
    token: login.accessToken,
    label: "Account support session",
  });

  // A Host opens the relay as a fallback while it advertises a direct listener.
  // Closing that pending relay before a Controller pairs must not end the session.
  const pendingHostSocket = await openLocalWebSocket(
    await screenUrl("host", host.identity),
    login.accessToken,
  );
  await new Promise((resolve) => setTimeout(resolve, 150));
  pendingHostSocket.close();
  await new Promise((resolve) => setTimeout(resolve, 500));
  const sessionAfterPendingClose = await request(
    `/api/sessions/${session.id}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (sessionAfterPendingClose.status !== "Approved") {
    throw new Error("Closing an unpaired relay fallback ended the approved session.");
  }

  try {
    hostSocket = await openLocalWebSocket(
      await screenUrl("host", host.identity),
      login.accessToken,
    );
    controllerSocket = await openLocalWebSocket(
      await screenUrl("controller", controller.identity),
      login.accessToken,
    );
    await expectControlState(hostSocket, true, "Account support initial Host state");
    await expectControlState(controllerSocket, true, "Account support initial Controller state");
    const frame = Buffer.from("screen-frame-smoke-test");
    hostSocket.sendFrame(0x2, frame);
    const relayed = await controllerSocket.receiveFrame();
    if (relayed.opcode !== 0x2 || !relayed.payload.equals(frame)) {
      throw new Error("The approved session did not relay the screen frame.");
    }

    const input = Buffer.from(JSON.stringify({
      type: "input",
      kind: "mouse-move",
      x: 0.5,
      y: 0.25,
    }));
    controllerSocket.sendFrame(0x1, input);
    const forwardedInput = await hostSocket.receiveFrame();
    if (forwardedInput.opcode !== 0x1 || !forwardedInput.payload.equals(input)) {
      throw new Error("Same-account support input was not relayed before any Host control message.");
    }
    await exerciseP0Relay(hostSocket, controllerSocket, "Account support session");

    hostSocket.sendFrame(0x1, Buffer.from('{"type":"control","enabled":false}'));
    await expectControlState(hostSocket, false, "Account support Host control revocation");
    await expectControlState(controllerSocket, false, "Account support Controller revocation");
    controllerSocket.sendFrame(0x1, input);
    await expectNoFrame(hostSocket, 400, "Account support revoked control");
    const disabledPowerRequest = Buffer.from(JSON.stringify({
      type: "power-request",
      requestId: crypto.randomUUID(),
      action: "restart",
    }));
    controllerSocket.sendFrame(0x1, disabledPowerRequest);
    await expectNoFrame(hostSocket, 400, "Account support power request while control is disabled");
    const disabledPowerResult = Buffer.from(JSON.stringify({
      type: "power-result",
      requestId: crypto.randomUUID(),
      action: "restart",
      ok: false,
      message: "Full control is not active for this session.",
    }));
    hostSocket.sendFrame(0x1, disabledPowerResult);
    const relayedPowerResult = await controllerSocket.receiveFrame();
    if (relayedPowerResult.opcode !== 0x1 || !relayedPowerResult.payload.equals(disabledPowerResult)) {
      throw new Error("A power result was not relayed to the Controller while control was disabled.");
    }
    hostSocket.sendFrame(0x1, Buffer.from('{"type":"control","enabled":true}'));
    await expectControlState(hostSocket, true, "Account support Host control re-enable");
    await expectControlState(controllerSocket, true, "Account support Controller control re-enable");
    const keyInput = Buffer.from(JSON.stringify({
      type: "input",
      kind: "key",
      vk: 66,
      down: true,
      extended: false,
    }));
    controllerSocket.sendFrame(0x1, keyInput);
    const reenabledInput = await hostSocket.receiveFrame();
    if (reenabledInput.opcode !== 0x1 || !reenabledInput.payload.equals(keyInput)) {
      throw new Error("Same-account support input was not relayed after control was re-enabled.");
    }

    dataHostSocket = await openLocalWebSocket(
      await dataUrl("host", host.identity),
      login.accessToken,
    );
    dataControllerSocket = await openLocalWebSocket(
      await dataUrl("controller", controller.identity),
      login.accessToken,
    );
    await exerciseDataChannel(dataHostSocket, dataControllerSocket, "Account support session");
    // Support-code sessions grant automatic control for same-account devices,
    // but they were not requested with Controller full access, so Terminal
    // messages are rejected even while the data channel is open.
    await expectDataRelayRejected({
      hostSocket: dataHostSocket,
      controllerSocket: dataControllerSocket,
      payload: terminalStartPayload(crypto.randomUUID()),
      label: "Account support-code session",
    });

    // A power request is only valid from the Controller. The relay must end a
    // session whose Host tries to send one instead of forwarding it.
    hostSocket.sendFrame(0x1, Buffer.from(JSON.stringify({
      type: "power-request",
      requestId: crypto.randomUUID(),
      action: "restart",
    })));
    await expectSocketClosed(
      controllerSocket,
      3000,
      "Account support Host power-request wrong direction",
    );
  } finally {
    dataControllerSocket?.close();
    dataHostSocket?.close();
    controllerSocket?.close();
    hostSocket?.close();
  }

  const endChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const endResource = `${session.id.replaceAll("-", "")}|host|${hostFingerprint}`;
  await request(`/api/sessions/${session.id}/end?fingerprint=${hostFingerprint}`, "POST", {
    role: "host",
    challengeId: endChallenge.id,
    signature: signProof(host.identity, "session-end", endChallenge, endResource),
  }, login.accessToken);

  const endedSession = await request(
    `/api/sessions/${session.id}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (endedSession.status !== "Ended") {
    throw new Error("The Host did not end the support session.");
  }
  await exerciseClearedDirectEndpoint({
    session,
    controller,
    token: login.accessToken,
  });
  const supportAfterSession = await request(
    `/api/devices/${hostId}/support?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (supportAfterSession.hasVerificationCode) {
    throw new Error("The verification code was not invalidated after the session ended.");
  }
  await requestSupportSession(supportSettings.verificationCode, 401);

  const refreshChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const refreshed = await request(
    `/api/devices/${hostId}/verification-code/refresh?fingerprint=${hostFingerprint}`,
    "POST",
    {
      challengeId: refreshChallenge.id,
      signature: signProof(
        host.identity,
        "support-code-refresh",
        refreshChallenge,
        hostId.replaceAll("-", ""),
      ),
    },
    login.accessToken,
  );
  if (!refreshed.verificationCode || refreshed.verificationCode === supportSettings.verificationCode) {
    throw new Error("Refreshing the verification code did not create a new code.");
  }

  const disableChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const disableResource = `${hostId.replaceAll("-", "")}|false|AfterEverySessionEnds`;
  const disabled = await request(
    `/api/devices/${hostId}/support?fingerprint=${hostFingerprint}`,
    "POST",
    {
      enabled: false,
      refreshPolicy: "AfterEverySessionEnds",
      challengeId: disableChallenge.id,
      signature: signProof(host.identity, "support-settings", disableChallenge, disableResource),
    },
    login.accessToken,
  );
  if (disabled.enabled || disabled.hasVerificationCode) {
    throw new Error("Disabling Remote Support did not clear its verification code.");
  }

  async function testGuestSupport() {
    const apiPrefix = "/api/guest";
    const host = await enrollDevice("Guest Support Host", undefined, apiPrefix);
    const controller = await enrollDevice("Guest Support Controller", undefined, apiPrefix);
    const hostFingerprint = host.device.fingerprint;
    const controllerFingerprint = controller.device.fingerprint;
    const hostId = host.device.id;
    const settingsChallenge = await request(`${apiPrefix}/challenges`, "POST");
    const settingsResource = `${hostId.replaceAll("-", "")}|true|AfterEverySessionEnds`;
    const settings = await request(
      `${apiPrefix}/devices/${hostId}/support?fingerprint=${hostFingerprint}`,
      "POST",
      {
        enabled: true,
        refreshPolicy: "AfterEverySessionEnds",
        challengeId: settingsChallenge.id,
        signature: signProof(host.identity, "support-settings", settingsChallenge, settingsResource),
      },
    );
    if (!settings.enabled || !settings.verificationCode) {
      throw new Error("Guest Remote Support did not return a temporary code.");
    }

    async function requestGuestSession(code, expectedStatus) {
      const normalizedCode = code.trim().toUpperCase();
      const challenge = await request(`${apiPrefix}/challenges`, "POST");
      const resource = `${host.device.supportId}|${controllerFingerprint}|${normalizedCode}`;
      return request(`${apiPrefix}/sessions/support`, "POST", {
        hostSupportId: host.device.supportId,
        controllerFingerprint,
        verificationCode: normalizedCode,
        challengeId: challenge.id,
        signature: signProof(controller.identity, "support-session-request", challenge, resource),
      }, undefined, expectedStatus);
    }

    const wrongCode = settings.verificationCode[0] === "2"
      ? `3${settings.verificationCode.slice(1)}`
      : `2${settings.verificationCode.slice(1)}`;
    await requestGuestSession(wrongCode, 401);
    const session = await requestGuestSession(settings.verificationCode, 202);
    if (session.status !== "Approved") {
      throw new Error("Guest support code did not authorize a session.");
    }
    const guestSupportActive = await request(
      `${apiPrefix}/sessions/active?fingerprint=${hostFingerprint}`,
    );
    const guestSupportEntry = guestSupportActive.find((entry) => entry.id === session.id);
    if (!guestSupportEntry) {
      throw new Error("The guest Host did not discover the guest support session.");
    }
    if (guestSupportEntry.fullAccess !== false) {
      throw new Error("Guest support must keep manual Host-granted control.");
    }

    async function guestScreenUrl(role, identity) {
      const challenge = await request(`${apiPrefix}/challenges`, "POST");
      const fingerprint = identity.fingerprint;
      const signature = signProof(
        identity,
        "screen-connect",
        challenge,
        `${session.id.replaceAll("-", "")}|${role}|${fingerprint}`,
      );
      return `${apiPrefix}/sessions/${session.id}/screen?role=${role}&fingerprint=${fingerprint}` +
        `&challengeId=${challenge.id}&signature=${encodeURIComponent(signature)}`;
    }
    async function guestDataUrl(role, identity) {
      const challenge = await request(`${apiPrefix}/challenges`, "POST");
      const fingerprint = identity.fingerprint;
      const signature = signProof(
        identity,
        "data-connect",
        challenge,
        `${session.id.replaceAll("-", "")}|${role}|${fingerprint}`,
      );
      return `${apiPrefix}/sessions/${session.id}/data?role=${role}&fingerprint=${fingerprint}` +
        `&challengeId=${challenge.id}&signature=${encodeURIComponent(signature)}`;
    }

    await exerciseDirectEndpoint({
      session,
      host,
      controller,
      token: undefined,
      apiPrefix,
      label: "Guest support session",
    });

    let hostSocket;
    let controllerSocket;
    let dataHostSocket;
    let dataControllerSocket;
    try {
      hostSocket = await openLocalWebSocket(
        await guestScreenUrl("host", host.identity),
      );
      controllerSocket = await openLocalWebSocket(
        await guestScreenUrl("controller", controller.identity),
      );
      await expectControlState(hostSocket, false, "Guest session initial Host state");
      await expectControlState(controllerSocket, false, "Guest session initial Controller state");
      const frame = Buffer.from("guest-screen-frame-smoke-test");
      hostSocket.sendFrame(0x2, frame);
      const relayed = await controllerSocket.receiveFrame();
      if (relayed.opcode !== 0x2 || !relayed.payload.equals(frame)) {
        throw new Error("Guest session did not relay the screen frame.");
      }

      hostSocket.sendFrame(0x1, Buffer.from('{"type":"control","enabled":true}'));
      await expectControlState(hostSocket, true, "Guest session Host control acknowledgement");
      await expectControlState(controllerSocket, true, "Guest session Controller control state");
      const input = Buffer.from(JSON.stringify({
        type: "input",
        kind: "key",
        vk: 65,
        down: true,
        extended: false,
      }));
      controllerSocket.sendFrame(0x1, input);
      const forwardedInput = await hostSocket.receiveFrame();
      if (forwardedInput.opcode !== 0x1 || !forwardedInput.payload.equals(input)) {
        throw new Error("Guest Controller input was not relayed to the Host.");
      }
      await exerciseP0Relay(hostSocket, controllerSocket, "Guest session");

      hostSocket.sendFrame(0x1, Buffer.from('{"type":"control","enabled":false}'));
      await expectControlState(hostSocket, false, "Guest session Host control revocation");
      await expectControlState(controllerSocket, false, "Guest session Controller revocation");

      dataHostSocket = await openLocalWebSocket(
        await guestDataUrl("host", host.identity),
      );
      dataControllerSocket = await openLocalWebSocket(
        await guestDataUrl("controller", controller.identity),
      );
      await exerciseDataChannel(dataHostSocket, dataControllerSocket, "Guest session");
      // Guest sessions keep manual Host-granted control and are not eligible
      // for Terminal even after the Host enables control.
      await expectDataRelayRejected({
        hostSocket: dataHostSocket,
        controllerSocket: dataControllerSocket,
        payload: terminalStartPayload(crypto.randomUUID()),
        label: "Guest support session",
      });

      // The relay must reject a power result whose message exceeds the decoded
      // character limit and close the session instead of forwarding it.
      hostSocket.sendFrame(0x1, Buffer.from(JSON.stringify({
        type: "power-result",
        requestId: crypto.randomUUID(),
        action: "restart",
        ok: true,
        message: "x".repeat(401),
      })));
      await expectSocketClosed(
        controllerSocket,
        3000,
        "Guest Host oversized power-result rejection",
      );
    } finally {
      dataControllerSocket?.close();
      dataHostSocket?.close();
      controllerSocket?.close();
      hostSocket?.close();
    }

    const endChallenge = await request(`${apiPrefix}/challenges`, "POST");
    const endResource = `${session.id.replaceAll("-", "")}|host|${hostFingerprint}`;
    await request(`${apiPrefix}/sessions/${session.id}/end?fingerprint=${hostFingerprint}`, "POST", {
      role: "host",
      challengeId: endChallenge.id,
      signature: signProof(host.identity, "session-end", endChallenge, endResource),
    });

    const endedSession = await request(`${apiPrefix}/sessions/${session.id}`);
    if (endedSession.status !== "Ended") {
      throw new Error("Guest Host did not end the support session.");
    }
    await exerciseClearedDirectEndpoint({
      session,
      controller,
      token: undefined,
      apiPrefix,
    });
    const supportAfterSession = await request(
      `${apiPrefix}/devices/${hostId}/support?fingerprint=${hostFingerprint}`,
    );
    if (supportAfterSession.hasVerificationCode) {
      throw new Error("Guest support code was not invalidated after the session.");
    }
  }

  await testGuestSupport();

  // The core flow above consumes most of the per-minute challenge budget and
  // all /api/sessions permits for the current fixed window. Wait for a fresh
  // window before exercising the full Terminal relay matrix.
  const terminalRateWindowDelayMs = 62000 - (Date.now() - viewOnlyRateWindowStartedAt);
  if (terminalRateWindowDelayMs > 0) {
    await delay(terminalRateWindowDelayMs);
  }

  const terminalSessionChallenge = await request(
    "/api/challenges",
    "POST",
    undefined,
    login.accessToken,
  );
  const terminalSession = await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    fullAccess: true,
    challengeId: terminalSessionChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      terminalSessionChallenge,
      `${viewOnlyResource}|full:1`,
    ),
  }, login.accessToken, 202);
  if (terminalSession.status !== "Approved") {
    throw new Error("A same-account full-control session was not approved for Terminal relay tests.");
  }
  try {
    await exerciseEligibleTerminalRelay({
      session: terminalSession,
      host,
      controller,
      token: login.accessToken,
      label: "Full-control account session",
    });
  } finally {
    const terminalEndChallenge = await request(
      "/api/challenges",
      "POST",
      undefined,
      login.accessToken,
    );
    await request(
      `/api/sessions/${terminalSession.id}/end?fingerprint=${hostFingerprint}`,
      "POST",
      {
        role: "host",
        challengeId: terminalEndChallenge.id,
        signature: signProof(
          host.identity,
          "session-end",
          terminalEndChallenge,
          `${terminalSession.id.replaceAll("-", "")}|host|${hostFingerprint}`,
        ),
      },
      login.accessToken,
    );
  }
  console.log("PASS terminal relay allowlist, direction, payload bounds, control-off drop, and ineligible-session rejection");
  console.log("PASS: email account flow with refresh-token rotation, automatic same-account session approval, automatic full-control state for same-account support, view-only full-access marking, guest login-free support with manual control, Google OAuth configuration status, signed device enrollment, presence heartbeat and session participant presence refresh, code authorization, screen-frame relay, P0 protocol/feedback/probe/input-rate/power-request/power-result relay for same-account and guest sessions, control-disabled power-request filtering and server-side power-result relay, invalid oversized power-result rejection, wrong-direction power-request rejection, terminal-start/input/close/output/exit/error relay with strict base64 and bounds for eligible full-control sessions, Terminal drop without a screen room or while control is off, Terminal rejection for view-only, self-session, transfer-only, support-code, and guest sessions, file-transfer data relay including chunk acknowledgements, clipboard batches, and data-channel keepalive for same-account and guest sessions, session end, and code invalidation/refresh.");
}

run().catch((error) => {
  console.error(error instanceof Error ? error.stack ?? error.message : String(error));
  process.exitCode = 1;
}).finally(() => agent.destroy());
