using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

namespace IH.Client;

public partial class Kuzua
{
    // A complete survey can exceed the ENet MTU. Keep each RPC small. A lost
    // piece must never leave units and fog on different simulation frames.
    private const int PartSize = 1120;
    private long _nextWorldFrame;
    private readonly FrameInbox _incomingWorld = new();

    private sealed class FrameInbox
    {
        private sealed class Pending(int count)
        {
            public readonly byte[][] Parts = new byte[count][];
            public int Missing = count;
        }
        private readonly Dictionary<long,Pending> _pending = new();
        private long _applied;
        public void Reset() { _pending.Clear(); _applied=0; }

        public byte[]? Add(long frame,int index,int count,byte[] part)
        {
            if (frame <= _applied || count is <1 or >512 || index<0 || index>=count ||
                part.Length is 0 or >PartSize || index<count-1 && part.Length!=PartSize) return null;
            if (!_pending.TryGetValue(frame,out var pending))
            {
                // Retain two incomplete frames for normal packet reordering.
                if (_pending.Count==2)
                {
                    long oldest=_pending.Keys.Min();
                    if (frame<oldest) return null;
                    _pending.Remove(oldest);
                }
                _pending[frame]=pending=new Pending(count);
            }
            if (count!=pending.Parts.Length || pending.Parts[index]!=null) return null;
            pending.Parts[index]=part;
            if (--pending.Missing!=0) return null;
            _applied=frame;
            _pending.Remove(frame);
            if (_pending.Count!=0)
            {
                long other=_pending.Keys.First();
                if (other<frame) _pending.Remove(other);
            }
            if (count==1) return part;
            var result = new byte[(count-1)*PartSize+pending.Parts[^1].Length];
            for(int i=0;i<count;i++) pending.Parts[i].CopyTo(result,i*PartSize);
            return result;
        }
    }

    private void SendWorld(long peer,byte[] payload)
    {
        long frame=++_nextWorldFrame;
        int count=(payload.Length+PartSize-1)/PartSize;
        for (int i=0;i<count;i++)
        {
            var part = count==1 ? payload : payload.AsSpan(i*PartSize,Math.Min(PartSize,payload.Length-i*PartSize)).ToArray();
            RpcId(peer,nameof(ReceiveWorldPart),frame,i,count,part);
        }
    }

    [Rpc(MultiplayerApi.RpcMode.Authority,TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable)]
    private void ReceiveWorldPart(long frame,int index,int count,byte[] part)
    {
        if (IsAuthority || _lobbyWaiting) return;
        if (_incomingWorld.Add(frame,index,count,part) is { } complete) ReceiveWorld(complete);
    }
}
