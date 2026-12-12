import { useFocusEffect, useRouter } from "expo-router";
import { useCallback } from "react";

// A link to no route changes nothing on screen: the person stays where they were, or starts on the
// first screen when the link opened the application. A <Redirect> would leave a second first screen
// under Android's Back.
export default function NotFoundRoute() {
  const router = useRouter();
  useFocusEffect(
    useCallback(() => {
      if (router.canGoBack()) router.back();
      else router.replace("/");
    }, [router]),
  );
  return null;
}
