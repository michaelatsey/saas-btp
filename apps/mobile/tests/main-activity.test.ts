/** @jest-environment node */
import { keepNewIntent } from "../config/keep-new-intent";
import { generatedActivity } from "./generated-activity";

// The activity a build gets. The tests and the CI compile no Kotlin: they read it.
it("keeps a new intent that carries a link as the activity's own, then hands on every intent", () => {
  const activity = generatedActivity();
  expect(activity.match(/onNewIntent\(intent: /g)).toHaveLength(1);
  expect(activity).toContain(
    [
      "  override fun onNewIntent(intent: android.content.Intent) {",
      "    if (intent.action == android.content.Intent.ACTION_VIEW && intent.data != null) setIntent(intent)",
      "    super.onNewIntent(intent)",
      "  }",
    ].join("\n"),
  );
}, 70_000);

describe("an activity the plugin does not know stops the build", () => {
  const known = "class MainActivity : ReactActivity() {\n}\n";

  it("changes the one it knows", () => {
    expect(keepNewIntent({ language: "kt", contents: known })).toContain("setIntent(intent)");
  });

  it.each([
    ["in Java", { language: "java", contents: known }],
    ["of another class line", { language: "kt", contents: "class MainActivity : OtherActivity() {\n}\n" }],
    ["with an onNewIntent of its own", { language: "kt", contents: "class MainActivity : ReactActivity() {\n  override fun onNewIntent(intent: Intent) {}\n}\n" }],
  ] as const)("%s", (_name, activity) => {
    expect(() => keepNewIntent(activity)).toThrow(/config\/keep-new-intent\.ts/);
  });
});
