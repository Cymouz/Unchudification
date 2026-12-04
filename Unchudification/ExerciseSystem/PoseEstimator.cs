using System;
using System.IO;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Unchudification.ExerciseSystem;

/// <summary>COCO keypoint order used by MoveNet.</summary>
public enum BodyPart
{
    Nose,
    LeftEye,
    RightEye,
    LeftEar,
    RightEar,
    LeftShoulder,
    RightShoulder,
    LeftElbow,
    RightElbow,
    LeftWrist,
    RightWrist,
    LeftHip,
    RightHip,
    LeftKnee,
    RightKnee,
    LeftAnkle,
    RightAnkle
}

/// <summary>A keypoint in source-frame pixel coordinates (Y grows downwards).</summary>
public readonly record struct PoseKeypoint(float X, float Y, float Score);

public sealed class Pose
{
    public const int KeypointCount = 17;

    public Pose(PoseKeypoint[] keypoints)
    {
        if (keypoints.Length != KeypointCount)
        {
            throw new ArgumentException($"A pose needs {KeypointCount} keypoints.", nameof(keypoints));
        }

        Keypoints = keypoints;
    }

    public PoseKeypoint[] Keypoints { get; }
    public PoseKeypoint this[BodyPart part] => Keypoints[(int)part];
}

public interface IPoseEstimator : IDisposable
{
    Pose Estimate(CameraFrame frame);
}

/// <summary>
/// MoveNet SinglePose Lightning on the ONNX Runtime CPU provider. Construct when a
/// challenge starts and dispose when it ends; the model stays on disk in between.
/// </summary>
public sealed class MoveNetPoseEstimator : IPoseEstimator
{
    public const int InputSize = 192;
    public const string DefaultModelFileName = "movenet-singlepose-lightning.onnx";

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly DenseTensor<int> _input = new(new[] { 1, InputSize, InputSize, 3 });

    public MoveNetPoseEstimator(string modelPath)
    {
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("The pose model file is missing.", modelPath);
        }

        // Two threads keep inference fast (~10 ms) without competing heavily with the game.
        using var options = new SessionOptions
        {
            IntraOpNumThreads = 2,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        _session = new InferenceSession(modelPath, options);
        _inputName = _session.InputMetadata.Keys.First();
    }

    public static string DefaultModelPath =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "PoseModels", DefaultModelFileName);

    public Pose Estimate(CameraFrame frame)
    {
        // Letterbox into a square so body proportions are preserved.
        var scale = (double)InputSize / Math.Max(frame.Width, frame.Height);
        var offsetX = (InputSize - (frame.Width * scale)) / 2;
        var offsetY = (InputSize - (frame.Height * scale)) / 2;
        FillInput(frame, scale, offsetX, offsetY);

        using var results = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_inputName, _input) });
        var output = results.First().AsTensor<float>();
        var keypoints = new PoseKeypoint[Pose.KeypointCount];
        for (var index = 0; index < keypoints.Length; index++)
        {
            var y = output[0, 0, index, 0] * InputSize;
            var x = output[0, 0, index, 1] * InputSize;
            keypoints[index] = new PoseKeypoint(
                (float)((x - offsetX) / scale),
                (float)((y - offsetY) / scale),
                output[0, 0, index, 2]);
        }

        return new Pose(keypoints);
    }

    public void Dispose()
    {
        _session.Dispose();
    }

    private void FillInput(CameraFrame frame, double scale, double offsetX, double offsetY)
    {
        var buffer = _input.Buffer.Span;
        var pixels = frame.BgraPixels;
        var stride = frame.Width * 4;
        var target = 0;
        for (var y = 0; y < InputSize; y++)
        {
            var sourceY = (int)((y + 0.5 - offsetY) / scale);
            var rowInside = sourceY >= 0 && sourceY < frame.Height;
            for (var x = 0; x < InputSize; x++, target += 3)
            {
                var sourceX = (int)((x + 0.5 - offsetX) / scale);
                if (!rowInside || sourceX < 0 || sourceX >= frame.Width)
                {
                    buffer[target] = 0;
                    buffer[target + 1] = 0;
                    buffer[target + 2] = 0;
                    continue;
                }

                var offset = (sourceY * stride) + (sourceX * 4);
                buffer[target] = pixels[offset + 2];
                buffer[target + 1] = pixels[offset + 1];
                buffer[target + 2] = pixels[offset];
            }
        }
    }
}
