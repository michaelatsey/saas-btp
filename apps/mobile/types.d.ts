// NetInfo ships its Jest mock without a declaration: it is the package's own module shape.
declare module "@react-native-community/netinfo/jest/netinfo-mock.js" {
  const mock: typeof import("@react-native-community/netinfo");
  export default mock;
}
