/**
 * Whether an address is the sign-in's return: the App Link's exact address, with any query or fragment.
 * Whether it answers a request of this application is the session's to say, by its `state`.
 */
export function isSignInReturn(url: string, returnUrl: string | undefined): boolean {
  return returnUrl !== undefined && url.split(/[?#]/, 1)[0] === returnUrl;
}
