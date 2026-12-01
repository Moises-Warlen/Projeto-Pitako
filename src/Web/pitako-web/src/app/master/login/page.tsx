import { redirect } from "next/navigation";

export default function MasterLoginRedirectPage() {
  redirect("/login");
}
