import type { SignInProblem } from "@/session/session";

/** What the person reads when a sign-in did not go through, each with what to do next. `offline` is BP-002 contract.md §7's text. */
export const SIGN_IN_MESSAGES: Record<SignInProblem, string> = {
  offline: "La connexion à votre compte demande du réseau. Réessayez une fois connecté.",
  closed: "La connexion n’a pas abouti. Réessayez.",
  failed: "La connexion n’a pas abouti. Réessayez.",
  unopened: "La page de connexion ne s’ouvre pas. Vérifiez qu’un navigateur est installé, puis réessayez.",
  stale: "Cette demande de connexion n’est plus valable. Recommencez.",
  ended: "Votre session est terminée. Connectez-vous à nouveau.",
  unavailable: "Cette version de l’application ne permet pas de se connecter. Prévenez la personne qui vous l’a installée.",
};
