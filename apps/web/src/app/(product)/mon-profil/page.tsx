import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/mon-profil");

export default function ProfilePage() {
  return <EntryPage path="/mon-profil" />;
}
