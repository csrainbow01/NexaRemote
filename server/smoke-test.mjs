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
      const header = Buffer.from([0x80 | opcode, 0x80 | payload.length]);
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

  const pendingChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const pendingResource = `${hostId.replaceAll("-", "")}|${controllerFingerprint}`;
  const pendingSession = await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    challengeId: pendingChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      pendingChallenge,
      pendingResource,
    ),
  }, login.accessToken, 202);
  if (pendingSession.status !== "Pending") {
    throw new Error("An account session request was not left pending for Host approval.");
  }
  const cancelChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const cancelResource =
    `${pendingSession.id.replaceAll("-", "")}|controller|${controllerFingerprint}`;
  await request(
    `/api/sessions/${pendingSession.id}/end?fingerprint=${controllerFingerprint}`,
    "POST",
    {
      role: "controller",
      challengeId: cancelChallenge.id,
      signature: signProof(controller.identity, "session-end", cancelChallenge, cancelResource),
    },
    login.accessToken,
  );
  const cancelledPendingSession = await request(
    `/api/sessions/${pendingSession.id}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (cancelledPendingSession.status !== "Ended") {
    throw new Error("A Controller could not cancel its pending account session.");
  }

  const accountChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const accountResource = `${hostId.replaceAll("-", "")}|${controllerFingerprint}`;
  const accountSession = await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    challengeId: accountChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      accountChallenge,
      accountResource,
    ),
  }, login.accessToken, 202);
  const pendingSessions = await request(
    `/api/sessions/pending?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (!pendingSessions.some((entry) => entry.id === accountSession.id)) {
    throw new Error("The Host did not receive the account session request.");
  }
  const approveChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const approveResource =
    `${accountSession.id.replaceAll("-", "")}|approve|${hostFingerprint}`;
  const approvedAccountSession = await request(
    `/api/sessions/${accountSession.id}/decision?fingerprint=${hostFingerprint}`,
    "POST",
    {
      approved: true,
      challengeId: approveChallenge.id,
      signature: signProof(host.identity, "session-decision", approveChallenge, approveResource),
    },
    login.accessToken,
  );
  if (approvedAccountSession.status !== "Approved") {
    throw new Error("The Host could not approve an account session.");
  }
  const accountEndChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const accountEndResource =
    `${accountSession.id.replaceAll("-", "")}|controller|${controllerFingerprint}`;
  await request(
    `/api/sessions/${accountSession.id}/end?fingerprint=${controllerFingerprint}`,
    "POST",
    {
      role: "controller",
      challengeId: accountEndChallenge.id,
      signature: signProof(
        controller.identity,
        "session-end",
        accountEndChallenge,
        accountEndResource,
      ),
    },
    login.accessToken,
  );

  const trustedControllerPath =
    `/api/trusted-controllers?fingerprint=${hostFingerprint}`;
  const initialTrustedControllers = await request(
    trustedControllerPath,
    "GET",
    undefined,
    login.accessToken,
  );
  if (initialTrustedControllers.length !== 0) {
    throw new Error("A Controller was trusted without Host consent.");
  }

  const trustRequestChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const trustRequestResource = `${hostId.replaceAll("-", "")}|${controllerFingerprint}`;
  const trustRequest = await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    challengeId: trustRequestChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      trustRequestChallenge,
      trustRequestResource,
    ),
  }, login.accessToken, 202);
  const trustApproveChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const trustApproveResource =
    `${trustRequest.id.replaceAll("-", "")}|approve|${hostFingerprint}|trust:1`;
  const trustedDecision = await request(
    `/api/sessions/${trustRequest.id}/decision?fingerprint=${hostFingerprint}`,
    "POST",
    {
      approved: true,
      trustController: true,
      challengeId: trustApproveChallenge.id,
      signature: signProof(
        host.identity,
        "session-decision",
        trustApproveChallenge,
        trustApproveResource,
      ),
    },
    login.accessToken,
  );
  if (trustedDecision.status !== "Approved") {
    throw new Error("The Host could not approve and trust a Controller.");
  }

  const grantedControllers = await request(
    trustedControllerPath,
    "GET",
    undefined,
    login.accessToken,
  );
  if (!grantedControllers.some((entry) => entry.controllerFingerprint === controllerFingerprint)) {
    throw new Error("The Host-approved Controller trust was not persisted.");
  }
  const trustSessionEndChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const trustSessionEndResource =
    `${trustRequest.id.replaceAll("-", "")}|controller|${controllerFingerprint}`;
  await request(
    `/api/sessions/${trustRequest.id}/end?fingerprint=${controllerFingerprint}`,
    "POST",
    {
      role: "controller",
      challengeId: trustSessionEndChallenge.id,
      signature: signProof(
        controller.identity,
        "session-end",
        trustSessionEndChallenge,
        trustSessionEndResource,
      ),
    },
    login.accessToken,
  );

  const trustedRequestChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const trustedRequest = await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    challengeId: trustedRequestChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      trustedRequestChallenge,
      trustRequestResource,
    ),
  }, login.accessToken, 202);
  if (trustedRequest.status !== "Approved") {
    throw new Error("A trusted Controller did not receive automatic session approval.");
  }
  const trustedActiveSessions = await request(
    `/api/sessions/trusted-active?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (!trustedActiveSessions.some((entry) => entry.id === trustedRequest.id)) {
    throw new Error("The Host could not discover an auto-approved trusted session.");
  }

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
      trustRequestResource,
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
      `${trustRequestResource}|full:1`,
    ),
  }, login.accessToken, 202);
  if (fullAccessRequest.status !== "Pending") {
    throw new Error("A trusted Controller full-access request skipped Host approval.");
  }
  const fullAccessPending = await request(
    `/api/sessions/pending?fingerprint=${hostFingerprint}`,
    "GET",
    undefined,
    login.accessToken,
  );
  const fullAccessEntry = fullAccessPending.find((entry) => entry.id === fullAccessRequest.id);
  if (!fullAccessEntry || fullAccessEntry.fullAccessRequested !== true) {
    throw new Error("The Host pending list did not expose the full-access request.");
  }
  const fullAccessCancelChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const fullAccessCancelResource =
    `${fullAccessRequest.id.replaceAll("-", "")}|controller|${controllerFingerprint}`;
  await request(
    `/api/sessions/${fullAccessRequest.id}/end?fingerprint=${controllerFingerprint}`,
    "POST",
    {
      role: "controller",
      challengeId: fullAccessCancelChallenge.id,
      signature: signProof(
        controller.identity,
        "session-end",
        fullAccessCancelChallenge,
        fullAccessCancelResource,
      ),
    },
    login.accessToken,
  );

  const revokeChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const revokeResource = `${hostFingerprint}|${controllerFingerprint}`;
  await request(
    `/api/trusted-controllers/revoke?fingerprint=${hostFingerprint}`,
    "POST",
    {
      controllerFingerprint,
      challengeId: revokeChallenge.id,
      signature: signProof(
        host.identity,
        "trusted-controller-revoke",
        revokeChallenge,
        revokeResource,
      ),
    },
    login.accessToken,
    204,
  );
  const revokedSession = await request(
    `/api/sessions/${trustedRequest.id}`,
    "GET",
    undefined,
    login.accessToken,
  );
  if (revokedSession.status !== "Ended") {
    throw new Error("Revoking a Controller did not end its active session.");
  }
  const revokedControllers = await request(
    trustedControllerPath,
    "GET",
    undefined,
    login.accessToken,
  );
  if (revokedControllers.length !== 0) {
    throw new Error("The revoked Controller remained in the trust list.");
  }

  const postRevocationChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const postRevocationRequest = await request("/api/sessions", "POST", {
    hostDeviceId: hostId,
    controllerFingerprint,
    challengeId: postRevocationChallenge.id,
    signature: signProof(
      controller.identity,
      "session-request",
      postRevocationChallenge,
      trustRequestResource,
    ),
  }, login.accessToken, 202);
  if (postRevocationRequest.status !== "Pending") {
    throw new Error("A revoked Controller still received automatic session approval.");
  }
  const windowTrustApproveChallenge = await request(
    "/api/challenges",
    "POST",
    undefined,
    login.accessToken,
  );
  const windowTrustApproveResource =
    `${postRevocationRequest.id.replaceAll("-", "")}|approve|${hostFingerprint}`;
  const windowTrustApproved = await request(
    `/api/sessions/${postRevocationRequest.id}/decision?fingerprint=${hostFingerprint}`,
    "POST",
    {
      approved: true,
      challengeId: windowTrustApproveChallenge.id,
      signature: signProof(
        host.identity,
        "session-decision",
        windowTrustApproveChallenge,
        windowTrustApproveResource,
      ),
    },
    login.accessToken,
  );
  if (windowTrustApproved.status !== "Approved") {
    throw new Error("The Host could not approve the session used for window trust.");
  }
  const windowTrustChallenge = await request(
    "/api/challenges",
    "POST",
    undefined,
    login.accessToken,
  );
  const windowTrustResource =
    `${postRevocationRequest.id.replaceAll("-", "")}|trust|${hostFingerprint}`;
  const windowTrustedController = await request(
    `/api/sessions/${postRevocationRequest.id}/trust?fingerprint=${hostFingerprint}`,
    "POST",
    {
      challengeId: windowTrustChallenge.id,
      signature: signProof(
        host.identity,
        "session-trust",
        windowTrustChallenge,
        windowTrustResource,
      ),
    },
    login.accessToken,
  );
  if (windowTrustedController.controllerFingerprint !== controllerFingerprint) {
    throw new Error("Window trust returned the wrong Controller.");
  }
  const windowTrustList = await request(
    trustedControllerPath,
    "GET",
    undefined,
    login.accessToken,
  );
  if (!windowTrustList.some((entry) => entry.controllerFingerprint === controllerFingerprint)) {
    throw new Error("Trusting a Controller from an active session was not persisted.");
  }
  const postRevocationCancelChallenge = await request("/api/challenges", "POST", undefined, login.accessToken);
  const postRevocationCancelResource =
    `${postRevocationRequest.id.replaceAll("-", "")}|controller|${controllerFingerprint}`;
  await request(
    `/api/sessions/${postRevocationRequest.id}/end?fingerprint=${controllerFingerprint}`,
    "POST",
    {
      role: "controller",
      challengeId: postRevocationCancelChallenge.id,
      signature: signProof(
        controller.identity,
        "session-end",
        postRevocationCancelChallenge,
        postRevocationCancelResource,
      ),
    },
    login.accessToken,
  );
  const windowTrustRevokeChallenge = await request(
    "/api/challenges",
    "POST",
    undefined,
    login.accessToken,
  );
  await request(
    `/api/trusted-controllers/revoke?fingerprint=${hostFingerprint}`,
    "POST",
    {
      controllerFingerprint,
      challengeId: windowTrustRevokeChallenge.id,
      signature: signProof(
        host.identity,
        "trusted-controller-revoke",
        windowTrustRevokeChallenge,
        revokeResource,
      ),
    },
    login.accessToken,
    204,
  );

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

  let hostSocket;
  let controllerSocket;
  try {
    hostSocket = await openLocalWebSocket(
      await screenUrl("host", host.identity),
      login.accessToken,
    );
    controllerSocket = await openLocalWebSocket(
      await screenUrl("controller", controller.identity),
      login.accessToken,
    );
    await expectControlState(hostSocket, false, "Account session initial Host state");
    await expectControlState(controllerSocket, false, "Account session initial Controller state");
    const earlyInput = Buffer.from(JSON.stringify({
      type: "input",
      kind: "mouse-button",
      button: "left",
      down: true,
      x: 0.1,
      y: 0.1,
    }));
    controllerSocket.sendFrame(0x1, earlyInput);
    await expectNoFrame(hostSocket, 400, "Account session view-only input");
    const frame = Buffer.from("screen-frame-smoke-test");
    hostSocket.sendFrame(0x2, frame);
    const relayed = await controllerSocket.receiveFrame();
    if (relayed.opcode !== 0x2 || !relayed.payload.equals(frame)) {
      throw new Error("The approved session did not relay the screen frame.");
    }

    hostSocket.sendFrame(0x1, Buffer.from('{"type":"control","enabled":true}'));
    await expectControlState(hostSocket, true, "Account session Host control acknowledgement");
    await expectControlState(controllerSocket, true, "Account session Controller control state");

    const input = Buffer.from(JSON.stringify({
      type: "input",
      kind: "mouse-move",
      x: 0.5,
      y: 0.25,
    }));
    controllerSocket.sendFrame(0x1, input);
    const forwardedInput = await hostSocket.receiveFrame();
    if (forwardedInput.opcode !== 0x1 || !forwardedInput.payload.equals(input)) {
      throw new Error("The Controller input was not relayed to the Host after control was enabled.");
    }

    hostSocket.sendFrame(0x1, Buffer.from('{"type":"control","enabled":false}'));
    await expectControlState(hostSocket, false, "Account session Host control revocation");
    await expectControlState(controllerSocket, false, "Account session Controller revocation");
    controllerSocket.sendFrame(0x1, input);
    await expectNoFrame(hostSocket, 400, "Account session revoked control");
  } finally {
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

    let hostSocket;
    let controllerSocket;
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

      hostSocket.sendFrame(0x1, Buffer.from('{"type":"control","enabled":false}'));
      await expectControlState(hostSocket, false, "Guest session Host control revocation");
      await expectControlState(controllerSocket, false, "Guest session Controller revocation");
    } finally {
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
    const supportAfterSession = await request(
      `${apiPrefix}/devices/${hostId}/support?fingerprint=${hostFingerprint}`,
    );
    if (supportAfterSession.hasVerificationCode) {
      throw new Error("Guest support code was not invalidated after the session.");
    }
  }

  await testGuestSupport();
  console.log("PASS: email account flow with refresh-token rotation, guest login-free support, Google OAuth configuration status, signed device enrollment, trusted-controller approval/revocation, full-access Host approval request, code authorization, screen-frame relay, Host-granted input control, session end, and code invalidation/refresh.");
}

run().catch((error) => {
  console.error(error instanceof Error ? error.message : String(error));
  process.exitCode = 1;
}).finally(() => agent.destroy());
