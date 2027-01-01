import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/account/notifications");

export default function NotificationsPage() {
  return <EntryPage path="/account/notifications" />;
}
