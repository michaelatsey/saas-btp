import { type ConfigPlugin, withMainActivity } from "expo/config-plugins";

// Android restores an application it ended with the intent that first opened it, then gives the sign-in's
// return to the activity's `onNewIntent`, often before React Native is ready: React Native then drops the
// link, and `Linking.getInitialURL` keeps reading the first intent, since nothing calls `setIntent`
// (https://developer.android.com/reference/android/app/Activity#onNewIntent(android.content.Intent)).
//
// So the generated activity keeps a new intent as its own when it is an App Link's. Any other, the
// launcher's for example, leaves a return not read yet in place. The activity holds one link, the last one:
// a link replaced here before React Native could give it to the session is lost, a known limit. It sends
// nothing, its request stays pending, and the person can start again. (React Native also reads the data of
// NFC intents: this application declares none.)
//
// Neither the tests nor the CI compile this Kotlin: after a change here, compile the generated project once.
const CLASS_LINE = "class MainActivity : ReactActivity() {\n";
const ON_NEW_INTENT = `  // Written by config/keep-new-intent.ts.
  override fun onNewIntent(intent: android.content.Intent) {
    if (intent.action == android.content.Intent.ACTION_VIEW && intent.data != null) setIntent(intent)
    super.onNewIntent(intent)
  }

`;

/** The activity's source with its `onNewIntent`. An activity it does not know throws, which stops the build. */
export function keepNewIntent({ language, contents }: { language: string; contents: string }): string {
  if (language !== "kt" || contents.split(CLASS_LINE).length !== 2 || contents.includes("onNewIntent")) {
    throw new Error("config/keep-new-intent.ts does not know this MainActivity: read what Expo generates now, then adapt it.");
  }
  return contents.replace(CLASS_LINE, `${CLASS_LINE}${ON_NEW_INTENT}`);
}

const withKeptNewIntent: ConfigPlugin = (config) =>
  withMainActivity(config, (activity) => {
    activity.modResults.contents = keepNewIntent(activity.modResults);
    return activity;
  });

export default withKeptNewIntent;
