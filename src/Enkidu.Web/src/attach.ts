import { Refusal, send, upload } from './api';
import { compose } from './files';

const pictureTypes = ['image/png', 'image/jpeg', 'image/gif', 'image/webp'];
// What one message may carry, and how large each picture may be.
const mostPictures = 8;
const mostPictureBytes = 5 * 1024 * 1024;

async function shrink(picture: File): Promise<Blob> {
  const drawn = await createImageBitmap(picture);
  const scale = Math.min(1, 2048 / Math.max(drawn.width, drawn.height));
  const canvas = new OffscreenCanvas(Math.round(drawn.width * scale), Math.round(drawn.height * scale));
  canvas.getContext('2d')!.drawImage(drawn, 0, 0, canvas.width, canvas.height);
  return canvas.convertToBlob({ type: 'image/jpeg', quality: 0.85 });
}

async function asImage(picture: File): Promise<{ mediaType: string; data: string }> {
  const blob = picture.size > mostPictureBytes ? await shrink(picture) : picture;
  const url = await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result as string);
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(blob);
  });
  return { mediaType: blob.type, data: url.slice(url.indexOf(',') + 1) };
}

/**
 * Sends a message with what was attached. Every file is kept in the chat's folder, where the agent's tools can use it, and
 * pictures go with the message as well, for the model to see. A model chosen to make a picture with goes along.
 */
export async function sendWith(id: string, text: string, files: File[], imageModel?: string): Promise<void> {
  const pictures = files.filter(file => pictureTypes.includes(file.type)).slice(0, mostPictures);
  const notes: string[] = [];
  let unkept = false;
  for (const file of files) {
    try {
      notes.push(await upload(id, file));
    } catch (failure) {
      // A picture still reaches the model from a chat that has no folder to keep it in.
      if (!(failure instanceof Refusal && pictures.includes(file))) {
        throw failure;
      }

      unkept = true;
    }
  }

  const message = compose(text, notes);
  if (pictures.length > 0) {
    try {
      await send(id, message, await Promise.all(pictures.map(asImage)), imageModel);
      return;
    } catch (failure) {
      // A model that cannot be sent pictures still has them as files, if they were all kept.
      if (!(failure instanceof Refusal) || unkept) {
        throw failure;
      }
    }
  }

  await send(id, message, undefined, imageModel);
}
