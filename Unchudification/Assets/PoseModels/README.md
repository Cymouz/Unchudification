# Pose model

`movenet-singlepose-lightning.onnx` is Google's MoveNet SinglePose Lightning model
(Apache License 2.0), in the ONNX conversion published at
https://huggingface.co/Xenova/movenet-singlepose-lightning (`onnx/model.onnx`, tf2onnx 1.16.1).

- Input: `input`, int32 `[1, 192, 192, 3]`, RGB 0-255.
- Output: `output_0`, float `[1, 1, 17, 3]`: 17 COCO keypoints as (y, x, score), normalized 0-1.
- SHA-256: `1ad4f8d6c2f776a9967db3993c9ca740bc350104f9d37c151dc183fc29a464ad`

The model is loaded only while a challenge is active and released afterwards.
