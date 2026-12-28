using System.Text;

namespace SaasBtp.Identity.Features.StopPage;

/// <summary>
/// The stop page's one script (ADR-ARCH-080), served from the host's origin at <see cref="Path"/>: only a script reads a
/// link's fragment, where the notice's secret is (ADR-ARCH-057 decision 10). It sends the secret in the body of each post,
/// and leaves it in the address, so that a phone that reloads the page once its user has read the code keeps it.
/// </summary>
internal static class StopPageScript
{
    /// <summary>The script's path.</summary>
    public const string Path = "/stop/page.js";

    /// <summary>The script, UTF-8.</summary>
    public static readonly byte[] Bytes = Encoding.UTF8.GetBytes(Text);

    private const string Text = """
// The stop page's one script (ADR-ARCH-080). The notice's secret is in the fragment, which a browser never sends:
// it goes only in the JSON body of a post to this origin, never in a path or a query.
"use strict";
(() => {
  const element = (id) => document.getElementById(id);
  const main = element("stop-page");
  if (!main) return;
  const intro = element("stop-intro");
  const heading = element("stop-heading");
  const lead = element("stop-lead");
  const forms = element("stop-forms");
  const factorForm = element("stop-factor-form");
  const code = element("stop-code");
  const factorCode = element("stop-factor-code");
  const status = element("stop-status");
  const retry = element("stop-retry");
  const message = element("stop-message");
  const drawn = [...message.querySelectorAll("[data-status]")];
  const buttons = [...main.querySelectorAll("button")];
  const title = heading.textContent;
  const opening = status.textContent;

  // One more at each secret the address is given: an answer to an earlier one is dropped.
  let opened = 0;
  let secret = "";

  // The status each outcome is drawn with, that of its text (ADR-ARCH-091); a pending recovery has none.
  const statuses = {
    code_sent: "success",
    stopped: "success",
    nothing_to_stop: "neutral",
    too_soon: "warning",
    expired_code: "warning",
    factor_waits: "warning",
    took_effect: "warning",
    wrong_code: "destructive",
    code_not_sent: "destructive",
    failed: "destructive",
  };
  const draw = (name) => {
    message.className = name ? "message " + name : "message";
    for (const drawing of drawn) drawing.hidden = drawing.dataset.status !== name;
  };

  // What is wrong with a code is said under its field, and nowhere else (ADR-ARCH-092).
  const refuse = (input, text) => {
    const error = element(input.id + "-error");
    error.hidden = !text;
    error.querySelector("[role=alert]").textContent = text;
    if (text) {
      input.setAttribute("aria-invalid", "true");
      input.setAttribute("aria-describedby", error.id);
    } else {
      input.removeAttribute("aria-invalid");
      input.removeAttribute("aria-describedby");
    }
  };
  const clear = () => {
    refuse(code, "");
    refuse(factorCode, "");
  };

  const show = (answer, input) => {
    const over = ["stopped", "took_effect", "nothing_to_stop"].includes(answer.outcome);
    heading.textContent = answer.heading || title;
    intro.hidden = answer.outcome === "nothing_to_stop";
    lead.hidden = over;
    forms.hidden = over;
    if (answer.outcome === "pending") factorForm.hidden = !answer.acceptsFactorCode;
    const refused = answer.outcome === "wrong_code" && input;
    draw(refused ? undefined : statuses[answer.outcome]);
    status.textContent = refused ? "" : answer.text || "";
    if (refused) refuse(input, answer.text);
    // To the field that was sent, or without one to the title, or to what stands in its place.
    if (over) (intro.hidden ? status : heading).focus();
    else (input || code).focus();
  };

  // The server's answer, or null when there is none to show: no connection, or a failure answered with no body.
  const post = async (path, body) => {
    try {
      const answer = await fetch(path, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body),
        credentials: "omit",
        cache: "no-store",
      });
      return (answer.headers.get("Content-Type") || "").startsWith("application/json") ? await answer.json() : null;
    } catch {
      return null;
    }
  };

  const run = async (path, body, input) => {
    const current = opened;
    for (const button of buttons) button.disabled = true;
    draw();
    clear();
    status.textContent = "";
    const answer = await post(path, { secret, ...body });
    if (current !== opened) return;
    for (const button of buttons) button.disabled = false;
    // Without an answer the forms stay usable: a code may have been sent all the same.
    show(answer || { outcome: "failed", text: main.dataset.failure }, input);
  };

  // Until the host has said what the secret names, the page states nothing of a recovery and shows no form.
  const open = async () => {
    opened += 1;
    const current = opened;
    secret = location.hash.slice(1);
    code.value = "";
    factorCode.value = "";
    clear();
    intro.hidden = true;
    forms.hidden = true;
    factorForm.hidden = true;
    retry.hidden = true;
    draw("neutral");
    status.textContent = opening;
    const answer = await post("/stop/notice", { secret });
    if (current !== opened) return;
    for (const button of buttons) button.disabled = false;
    if (answer) {
      show(answer);
    } else {
      draw(statuses.failed);
      status.textContent = main.dataset.failure;
      retry.hidden = false;
    }
  };

  const digits = (input) => input.value.replace(/\s/g, "");
  element("stop-send").addEventListener("click", () => run("/stop/code", {}));
  element("stop-code-form").addEventListener("submit", (event) => {
    event.preventDefault();
    run("/stop", { code: digits(code) }, code);
  });
  factorForm.addEventListener("submit", (event) => {
    event.preventDefault();
    run("/stop", { factorCode: digits(factorCode) }, factorCode);
  });
  retry.addEventListener("click", open);
  window.addEventListener("hashchange", open);
  open();
})();
""";
}
