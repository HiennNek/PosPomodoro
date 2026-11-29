Place `movenet.onnx` here, or run `scripts\fetch-model.ps1 -Source <path>`.

Expected model:

- Input: float32 `[1, 192, 192, 3]`, RGB, pixel values `0..255`.
- Output: `[1, 1, 17, 3]`, ordered `y, x, confidence`.

The standard TensorFlow Hub MoveNet SinglePose Lightning/Thunder export matches
this layout. The agent also accepts NCHW input and integer input tensors.
Normalized `0..1` input is not rescaled automatically.
