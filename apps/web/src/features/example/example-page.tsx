import type { Metadata } from "next";
import { Suspense } from "react";

import { EntryContent } from "@/components/entry-page";
import { StatusBadge } from "@/components/status-badge";
import { PRODUCT_NAME } from "@/lib/product";
import { readSignInState } from "@/server/data/access-platform";

import { ExampleBanner } from "./example-banner";
import { NarrowTitle } from "./example-trail";
import { type Place, placeAt, titleOf } from "./places";

type Params = Promise<{ company: string; page?: string[] }>;

/** The place of an address, for a signed-in person only: the layout above does not render again on navigation, so it cannot tell. */
async function readPlace(params: Params): Promise<Place | undefined> {
  if ((await readSignInState()) !== "signed-in") return undefined;
  const { company, page = [] } = await params;
  return placeAt(`/exemple/${[company, ...page].join("/")}`);
}

/** The document's title: the product's name alone for whoever is not signed in. */
export async function exampleMetadata(params: Params): Promise<Metadata> {
  const place = await readPlace(params);
  return { title: place ? `${titleOf(place)} - ${PRODUCT_NAME}` : PRODUCT_NAME };
}

const REFUSED: Record<NonNullable<Place["refused"]>, [what: string, next: string]> = {
  site: ["Vous n'avez pas accès à ce chantier.", "Choisissez un autre chantier dans le menu."],
  page: ["Cette page n'est pas pour vous.", "La personne responsable de l'entreprise peut vous y donner accès."],
  unknown: ["Cette adresse ne mène à aucune page.", "Choisissez une page dans le menu."],
};

async function Content({ params }: { params: Params }) {
  const place = await readPlace(params);
  if (!place) return null;
  return (
    <>
      <ExampleBanner />
      <NarrowTitle title={titleOf(place)} />
      {place.entry && <EntryContent entry={place.entry} />}
      {place.refused && (
        <div className="flex max-w-xl flex-col gap-1">
          <p className="font-semibold">{REFUSED[place.refused][0]}</p>
          <p>{REFUSED[place.refused][1]}</p>
        </div>
      )}
    </>
  );
}

/** Every page of the example. */
export function ExamplePage({ params }: { params: Params }) {
  return (
    <Suspense fallback={<StatusBadge status="waiting">Lecture en cours</StatusBadge>}>
      <Content params={params} />
    </Suspense>
  );
}
