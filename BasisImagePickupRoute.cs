using System;
using System.Collections.Generic;

namespace Basis.ImagePickup
{
    /// <summary>
    /// How one transfer reaches its recipients: over the direct link it started on, or through the server. Once a recipient's
    /// link is gone, or a different one, the rest of the transfer stays on the server relay, because a new link would overtake
    /// the parts still travelling that way.
    /// </summary>
    internal sealed class BasisImagePickupRoute
    {
        // A null link marks a recipient settled on the relay.
        private readonly Dictionary<ushort, object> links = new Dictionary<ushort, object>();
        private ushort[] known;

        public ushort[] Direct { get; private set; } = Array.Empty<ushort>();
        public ushort[] Relayed { get; private set; } = Array.Empty<ushort>();

        public void Refresh(ushort[] recipients, Func<ushort, object> linkOf)
        {
            bool changed = !ReferenceEquals(known, recipients);
            int relayed = 0, recipientCount = recipients.Length;
            for (int i = 0; i < recipientCount; i++)
            {
                ushort recipient = recipients[i];
                bool seen = links.TryGetValue(recipient, out object link);
                if (!seen || link != null)
                {
                    object current = linkOf(recipient);
                    if (seen && !link.Equals(current))
                    {
                        current = null;
                    }
                    if (!seen || current == null)
                    {
                        links[recipient] = current;
                        changed = true;
                    }
                    link = current;
                }
                if (link == null)
                {
                    relayed++;
                }
            }
            if (!changed)
            {
                return;
            }
            known = recipients;
            Direct = new ushort[recipientCount - relayed];
            Relayed = new ushort[relayed];
            int direct = 0;
            relayed = 0;
            for (int i = 0; i < recipientCount; i++)
            {
                if (links[recipients[i]] == null)
                {
                    Relayed[relayed++] = recipients[i];
                }
                else
                {
                    Direct[direct++] = recipients[i];
                }
            }
        }
    }
}
