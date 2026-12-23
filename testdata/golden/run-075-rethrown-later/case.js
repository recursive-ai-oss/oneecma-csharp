let failure;
try {
  JSON.parse('{oops');
} catch (e) {
  failure = e;
}
function finish() {
  if (failure) throw failure;
}
finish();
