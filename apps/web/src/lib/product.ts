// What the screens say of the product, in the same words as the identity host's pages
// (`PageTexts`, ADR-ARCH-092): e2e/hosts-alike.spec.ts compares the two.
export const PRODUCT_NAME = "Rocelis";

export const STATEMENT = {
  title: "Le suivi des constats de sécurité sur vos chantiers.",
  /** For whoever has no company here, or is not known. */
  invitation: "Créez votre entreprise pour centraliser les contrôles, les non-conformités et les actions à mener, chantier par chantier.",
  /** For a signed-in person who has one. */
  company: "Vos contrôles, vos non-conformités et vos actions à mener, chantier par chantier.",
  points: [
    { title: "Constats de sécurité", text: "Relevez chaque écart constaté sur le terrain." },
    { title: "Actions correctives", text: "Suivez leur traitement jusqu'à leur clôture." },
    { title: "Par chantier", text: "Le suivi de chaque site, une vue d'ensemble pour l'entreprise." },
  ],
};
