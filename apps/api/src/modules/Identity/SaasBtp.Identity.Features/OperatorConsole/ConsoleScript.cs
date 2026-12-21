using System.Text;

namespace SaasBtp.Identity.Features.OperatorConsole;

/// <summary>
/// The operator console's one script (ADR-ARCH-074 decision 7), served from the host's origin at
/// <see cref="ConsoleNames.Script"/>: WebAuthn is reachable from script only. It reads the enrolment secret from
/// the fragment and drops it from the address, and posts the ceremonies' JSON to the console's endpoints. On the assisted
/// request's page (#286) the fragment holds the check page's token instead, posted once with the fields. On the dispute's
/// page (#288) it posts the fields, needing no token since a dispute sends nothing, and opens the recorded dispute.
/// </summary>
internal static class ConsoleScript
{
    /// <summary>The script, UTF-8.</summary>
    public static readonly byte[] Bytes = Encoding.UTF8.GetBytes(Text);

    private const string Text = """
// The operator console's one script (ADR-ARCH-074 decision 7): WebAuthn is a script API, so the passkey's
// ceremonies run here, posting JSON to the console's own endpoints. No inline script, no other origin.
"use strict";
(() => {
  const button = document.getElementById("console-action");
  const status = document.getElementById("console-status");
  if (!button || !status) return;

  // The enrolment link carries its secret in the fragment, which a browser never sends: it is read once
  // and removed from the address bar before anything else.
  const secret = location.hash.length > 1 ? location.hash.slice(1) : "";
  if (location.hash) history.replaceState(null, "", location.pathname);

  // The assisted request's page: the fragment is the check page's, token=..., which serves one request.
  const form = document.getElementById("assisted-form");
  let token = form ? new URLSearchParams(secret).get("token") || "" : "";
  const fields = document.getElementById("assisted-fields");
  if (fields) fields.disabled = !token;

  // The dispute's page: its fields are posted as they are; a recorded dispute is opened.
  const dispute = document.getElementById("dispute-form");

  const post = (path, body) => fetch(path, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
    credentials: "same-origin",
    cache: "no-store",
  });
  const fail = () => { status.textContent = button.dataset.failure || ""; };

  const run = async (action) => {
    if (action === "sign-out") {
      const answer = await post("/console/sign-out", {});
      if (!answer.ok) return fail();
      location.assign("/console/sign-in");
      return;
    }
    if (action === "sign-in") {
      const options = await post("/console/sign-in/options", {});
      if (!options.ok) return fail();
      const publicKey = PublicKeyCredential.parseRequestOptionsFromJSON(await options.json());
      const credential = await navigator.credentials.get({ publicKey });
      const answer = await post("/console/sign-in", credential.toJSON());
      if (!answer.ok) return fail();
      location.assign("/console");
      return;
    }
    if (action === "assisted") {
      if (!form.reportValidity()) return;
      const spent = token;
      token = "";
      const answer = await post("/console/assisted", {
        formerContact: form.elements.former.value,
        newContact: form.elements.added.value,
        requester: form.elements.requester.value,
        turnstileToken: spent,
      });
      if (answer.status === 422) token = spent;
      else fields.disabled = true;
      const type = answer.headers.get("Content-Type") || "";
      if (!type.startsWith("application/json")) return fail();
      status.textContent = (await answer.json()).text;
      if (answer.ok) form.reset();
      return;
    }
    if (action === "dispute") {
      if (!dispute.reportValidity()) return;
      const answer = await post("/console/disputes", {
        contact: dispute.elements.contact.value,
        subject: dispute.elements.subject.value,
        date: dispute.elements.date.value,
        reported: dispute.elements.reported.value,
        path: dispute.elements.path.value,
      });
      const type = answer.headers.get("Content-Type") || "";
      if (!type.startsWith("application/json")) return fail();
      const body = await answer.json();
      status.textContent = body.text;
      if (answer.status === 201 && body.location) location.assign(body.location);
      return;
    }
    if (action === "enrol") {
      const options = await post("/console/enrol/options", { secret });
      if (!options.ok) return fail();
      const publicKey = PublicKeyCredential.parseCreationOptionsFromJSON(await options.json());
      const credential = await navigator.credentials.create({ publicKey });
      const answer = await post("/console/enrol", { secret, credential: credential.toJSON() });
      if (!answer.ok) return fail();
      status.textContent = button.dataset.success || "";
      return;
    }
  };

  if (form) form.addEventListener("submit", (event) => { event.preventDefault(); button.click(); });
  if (dispute) dispute.addEventListener("submit", (event) => { event.preventDefault(); button.click(); });
  button.addEventListener("click", async () => {
    button.disabled = true;
    status.textContent = "";
    try {
      await run(button.dataset.action);
    } catch {
      if (fields) fields.disabled = !token;
      fail();
    } finally {
      button.disabled = false;
    }
  });
})();
""";
}
