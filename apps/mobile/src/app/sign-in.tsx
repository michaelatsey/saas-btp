import { useRouter } from "expo-router";
import { useCallback, useEffect } from "react";

import { SignInScreen } from "@/features/access-platform/SignInScreen";
import { useSession } from "@/session/session-context";

// The way in and the way back of the sign-in: its return opens this screen (+native-intent.ts).
export default function SignInRoute() {
  const router = useRouter();
  const { session, view } = useSession();
  const leave = useCallback(() => {
    if (router.canGoBack()) router.back();
    else router.replace("/");
  }, [router]);
  const signedIn = view.account === "signed-in";
  useEffect(() => {
    if (signedIn) leave();
  }, [signedIn, leave]);
  // The problem has been seen once the person leaves the screen.
  useEffect(() => session.dismiss, [session]);
  return <SignInScreen state={view.signIn} returns={view.returns} onSignIn={() => void session.signIn()} onLeave={leave} />;
}
