"""Builds Assets/WebGLTemplates/FuriousFuel/hands/hand_landmarker.task with MediaPipe's *lite* hand model.

MediaPipe ships hand_landmarker.task with the full hand model only. The lite one (hand_landmark_lite.tflite, the old
model_complexity=0) has the same inputs and outputs, but lacks the metadata MediaPipe Tasks needs to read pictures, so it
gets the full model's metadata here. Measured in the game's own worker: 14 ms a picture instead of 25, the same fist and
open-hand decisions on MediaPipe's test pictures, hand positions within half a percent of the picture.

Only needed to build the file again. Steps, in an empty folder:
  1. pip install flatbuffers
  2. Get flatc (github.com/google/flatbuffers/releases, the same version as the pip package) and TensorFlow's
     tensorflow/lite/schema/schema.fbs, then:  flatc --python --gen-object-api schema.fbs   (makes the tflite folder)
  3. Download https://storage.googleapis.com/mediapipe-assets/hand_landmark_lite.tflite
  4. python make_lite_hand_model.py <MediaPipe's original hand_landmarker.task> hand_landmark_lite.tflite hand_landmarker.task
"""
import sys
import zipfile

import flatbuffers
from tflite.Buffer import BufferT
from tflite.Metadata import MetadataT
from tflite.Model import Model, ModelT

original, lite_path, out_path = sys.argv[1:4]
bundle = zipfile.ZipFile(original)
full = ModelT.InitFromObj(Model.GetRootAsModel(bundle.read("hand_landmarks_detector.tflite"), 0))
lite = ModelT.InitFromObj(Model.GetRootAsModel(open(lite_path, "rb").read(), 0))


def shapes(model):
    graph = model.subgraphs[0]
    return [list(graph.tensors[i].shape) for i in list(graph.inputs) + list(graph.outputs)]


assert shapes(full) == shapes(lite), "the two models no longer take and give the same things"

metadata = next(m for m in full.metadata if m.name == b"TFLITE_METADATA")
buffer = BufferT()
buffer.data = full.buffers[metadata.buffer].data
lite.buffers.append(buffer)
entry = MetadataT()
entry.name = b"TFLITE_METADATA"
entry.buffer = len(lite.buffers) - 1
lite.metadata = [m for m in lite.metadata if m.name != b"TFLITE_METADATA"] + [entry]

builder = flatbuffers.Builder(8 * 1024 * 1024)
builder.Finish(lite.Pack(builder), file_identifier=b"TFL3")

with zipfile.ZipFile(out_path, "w", zipfile.ZIP_STORED) as out:  # MediaPipe reads the models straight from the file
    out.writestr("hand_detector.tflite", bundle.read("hand_detector.tflite"))
    out.writestr("hand_landmarks_detector.tflite", bytes(builder.Output()))
print("written", out_path)
