// The probe the container image's HEALTHCHECK runs (apps/web/Dockerfile, ADR-ARCH-068), since the
// image has neither curl nor wget: one GET of /health/ready on the loopback, at the port `next start`
// reads from PORT. Exit 0 on a 2xx; 1 on anything else, the cause on one line of stderr, which Docker
// keeps in the health log. Node.js built-ins only: it needs nothing of the application.
import { Agent, request } from "node:http";

// Covers the whole exchange, body included, and stays below the HEALTHCHECK's --timeout.
const DEADLINE_MS = 4000;
const url = `http://127.0.0.1:${process.env.PORT || 3000}/health/ready`;

function fail(cause) {
  process.stderr.write(`${url} ${cause}\n`, () => process.exit(1));
}

setTimeout(() => fail(`did not answer within ${DEADLINE_MS} ms.`), DEADLINE_MS);

// An agent of its own: the global one follows the proxy variables under NODE_USE_ENV_PROXY.
request(url, { agent: new Agent() }, (response) => {
  const { statusCode = 0 } = response;
  if (statusCode < 200 || statusCode > 299) return fail(`answered ${statusCode}.`);
  response.on("end", () => process.exit(0));
  response.on("error", (error) => fail(`failed: ${error.code ?? error.message}.`));
  response.resume();
})
  .on("error", (error) => fail(`failed: ${error.code ?? error.message}.`))
  .end();
