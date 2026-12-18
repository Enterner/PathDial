package io.pathdial.android;

import android.os.ParcelFileDescriptor;
import java.io.*;
import java.net.*;
import java.nio.*;
import java.nio.file.Files;
import java.util.*;
import hev.htproxy.TProxyService;

/** A socket pair supplies IPv4 packets without replacing the phone's active VPN. */
public class ForwardCheck {
    static short checksum(ByteBuffer b, int start, int sum) {
        for (int i=start;i<b.capacity();i+=2) sum+=b.getShort(i)&65535;
        while (sum>65535) sum=(sum&65535)+(sum>>>16);
        return (short)~sum;
    }
    static byte[] packet(int proto,int seq,int ack) {
        int len=proto==6?20:10;
        ByteBuffer b=ByteBuffer.allocate(20+len);
        b.putShort((short)0x4500).putShort((short)b.capacity()).putInt(0).put((byte)64).put((byte)proto)
            .putShort((short)0).putInt(0xc6120001).putInt(0x01020304);
        b.putShort(10,checksum(b,0,0));
        b.putShort((short)41000).putShort((short)12000);
        if (proto==6) {
            b.putInt(seq).putInt(ack).putShort((short)(ack==0?0x5002:0x5010)).putShort((short)65535).putInt(0);
            b.putShort(36,checksum(b,12,proto+len));
        } else b.putShort((short)len).putShort((short)0).putShort((short)42);
        return b.array();
    }
    public static void main(String[] args) throws Exception {
        File conf = new File("/data/local/tmp/pdcheck4/tunnel.yml");
        Files.write(conf.toPath(),("tunnel:\n  mtu: 1500\n  ipv4: 198.18.0.1\nsocks5:\n  address: 127.0.0.1\n  port: 1\n  udp: 'udp'\n").getBytes());
        ParcelFileDescriptor[] pair = ParcelFileDescriptor.createSocketPair();
        try (ServerSocket sink = new ServerSocket(0,4,InetAddress.getByName("127.0.0.1"));
             ServerSocket tcp = new ServerSocket(0,4,InetAddress.getByName("127.0.0.1"));
             AppRouter router = new AppRouter((proto,src,dst) -> {
                 if (!src.getAddress().getHostAddress().equals("198.18.0.1") || src.getPort()!=41000 ||
                     !dst.getAddress().getHostAddress().equals("1.2.3.4") || dst.getPort()!=12000) return -1;
                 return proto==6?12:13;
             },Map.of(12,tcp.getLocalPort(),13,sink.getLocalPort()))) {
            tcp.setSoTimeout(3500);
            sink.setSoTimeout(3500);
            if(!TProxyService.TProxyStartService(conf.getPath(),pair[0].getFd())) throw new IOException("start");
            Thread.sleep(250);
            OutputStream out=new FileOutputStream(pair[1].getFileDescriptor());
            InputStream in=new FileInputStream(pair[1].getFileDescriptor());
            out.write(packet(17,0,0));
            sink.accept().close();
            System.out.println("UDP redirected");
            out.write(packet(6,1,0));
            byte[] reply=new byte[1500];
            int size;
            do { size=in.read(reply); } while(size<40 || reply[9]!=6);
            out.write(packet(6,2,ByteBuffer.wrap(reply).getInt(24)+1));
            tcp.accept().close();
            System.out.println("TCP redirected");
            TProxyService.TProxyStopService();
        }
        System.out.println("FORWARD PASS");
        System.exit(0);
    }
}