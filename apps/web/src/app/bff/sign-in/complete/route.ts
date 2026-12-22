import { completeSignIn } from "@/server/bff/sign-in";

// The sign-in's last step, reached from the page /sign-in/complete: sets the session cookie.
export { completeSignIn as GET };
