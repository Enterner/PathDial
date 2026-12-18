package io.pathdial.android;

import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.AtomicFile;
import java.io.*;
import java.security.KeyStore;
import java.util.Arrays;
import javax.crypto.*;
import javax.crypto.spec.GCMParameterSpec;

/** Each file has its own random IV. Bind ciphertext to its record name. */
final class Vault {
    private final File dir;
    private final SecretKey key;
    private static final String ALIAS = "PathDial.cache.v1";

    Vault(File dir) throws Exception {
        this.dir = dir;
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if (ks.containsAlias(ALIAS)) key = (SecretKey) ks.getKey(ALIAS, null);
        else {
            KeyGenerator generator = KeyGenerator.getInstance("AES", "AndroidKeyStore");
            generator.init(new KeyGenParameterSpec.Builder(ALIAS,
                    KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes("GCM").setEncryptionPaddings("NoPadding").build());
            key = generator.generateKey();
        }
    }

    private AtomicFile file(String name) { return new AtomicFile(new File(dir, name)); }

    byte[] load(String name) throws Exception {
        byte[] bytes = file(name).readFully();
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.DECRYPT_MODE, key, new GCMParameterSpec(128, Arrays.copyOf(bytes, 12)));
        c.updateAAD(name.getBytes("UTF-8"));
        return c.doFinal(bytes, 12, bytes.length - 12);
    }

    void save(String name, byte[] data) throws Exception {
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.ENCRYPT_MODE, key);
        c.updateAAD(name.getBytes("UTF-8"));
        byte[] bytes = c.doFinal(data);
        AtomicFile target = file(name);
        FileOutputStream stream = target.startWrite();
        try {
            stream.write(c.getIV());
            stream.write(bytes);
            target.finishWrite(stream);
        } catch (Exception e) {
            target.failWrite(stream);
            throw e;
        }
    }

    void remove(String name) {
        if (!name.isEmpty()) file(name).delete();
    }
}
