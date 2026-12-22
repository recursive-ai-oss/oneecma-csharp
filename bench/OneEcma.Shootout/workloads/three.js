// Vector, matrix and quaternion work, the maths a scene graph does every frame.
function __run() {
  var scene = new THREE.Group();
  var meshes = [];
  for (var i = 0; i < 300; i++) {
    var o = new THREE.Object3D();
    o.position.set(i % 17, (i * 3) % 11, -(i % 7));
    o.rotation.set(i * 0.01, i * 0.02, i * 0.03);
    (i % 10 === 0 ? scene : meshes[meshes.length - 1]).add(o);
    meshes.push(o);
  }
  var camera = new THREE.PerspectiveCamera(60, 1.5, 0.1, 1000);
  camera.position.set(0, 0, 40);
  camera.updateMatrixWorld();
  var frustum = new THREE.Frustum(), m = new THREE.Matrix4(), v = new THREE.Vector3(), q = new THREE.Quaternion(), sum = 0, visible = 0;
  var sphere = new THREE.Sphere(new THREE.Vector3(), 1);
  for (var frame = 0; frame < 10; frame++) {
    scene.rotation.y = frame * 0.1;
    scene.updateMatrixWorld(true);
    m.multiplyMatrices(camera.projectionMatrix, camera.matrixWorldInverse);
    frustum.setFromProjectionMatrix(m);
    for (var j = 0; j < meshes.length; j++) {
      v.setFromMatrixPosition(meshes[j].matrixWorld);
      sphere.center.copy(v);
      if (frustum.intersectsSphere(sphere)) visible++;
      q.setFromRotationMatrix(meshes[j].matrixWorld);
      v.applyQuaternion(q).normalize();
      sum += v.x + v.y * 2 + v.z * 3;
    }
  }
  return visible + ' ' + sum.toFixed(6);
}
