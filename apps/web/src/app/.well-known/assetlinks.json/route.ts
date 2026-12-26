// What Android reads to verify that the field application may open the sign-in's return on this hostname
// (ADR-ARCH-088, https://developer.android.com/training/app-links/verify-applinks). Without it, the return
// opens in the browser. The fingerprint is the public one of the certificate EAS signs the staging build
// with. The development build is not named: a developer approves its link by hand.
const STATEMENTS = [
  {
    relation: ["delegate_permission/common.handle_all_urls"],
    target: {
      namespace: "android_app",
      package_name: "com.atseandco.rocelis.staging",
      sha256_cert_fingerprints: ["63:37:EC:90:CB:D8:61:95:C6:B4:62:71:B9:A2:95:DD:3D:3E:9C:39:48:BC:B1:3A:32:20:28:FE:92:67:43:DB"],
    },
  },
];

export function GET(): Response {
  return Response.json(STATEMENTS);
}
